using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

// Core Audio calls the sink from its own thread. Leave all COM queries and
// reference releases to the monitor's MTA thread. The RCW holds the new session
// alive until it is picked up, including sessions not in the initial snapshot.
[ComVisible(true), Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionNotification {
    [PreserveSig] int OnSessionCreated([MarshalAs(UnmanagedType.IUnknown)] object session);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class CaptureNotifications : IAudioSessionNotification {
    readonly Queue<object> pending=new Queue<object>();
    readonly AutoResetEvent changed;
    bool closed;

    internal CaptureNotifications(AutoResetEvent signal){changed=signal;}
    public int OnSessionCreated(object session){
        lock(pending){
            if(!closed && session!=null){
                pending.Enqueue(session);
                changed.Set();
            }
        }
        return 0;
    }
    internal object Take(bool closing){
        lock(pending){
            if(closing)closed=true;
            return pending.Count==0?null:pending.Dequeue();
        }
    }
}

[ComVisible(true),Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISessionEvents {
    [PreserveSig] int DisplayName(IntPtr name,IntPtr context);
    [PreserveSig] int Icon(IntPtr icon,IntPtr context);
    [PreserveSig] int Volume(float volume,int muted,IntPtr context);
    [PreserveSig] int Channels(uint count,IntPtr levels,uint changed,IntPtr context);
    [PreserveSig] int Grouping(IntPtr group,IntPtr context);
    [PreserveSig] int State(int state);
    [PreserveSig] int Disconnected(int reason);
}

[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class SessionEvents : ISessionEvents {
    readonly AutoResetEvent wake;
    public SessionEvents(AutoResetEvent changed){wake=changed;}
    public int DisplayName(IntPtr name,IntPtr context){return 0;}
    public int Icon(IntPtr icon,IntPtr context){return 0;}
    public int Volume(float volume,int muted,IntPtr context){return 0;}
    public int Channels(uint count,IntPtr levels,uint changed,IntPtr context){return 0;}
    public int Grouping(IntPtr group,IntPtr context){return 0;}
    public int State(int state){
        try{wake.Set();}catch(ObjectDisposedException){}
        return 0;
    }
    public int Disconnected(int reason){return State(2);}
}

// Observe the recording side of the virtual cable. This never opens an audio
// stream, changes a default device or falls back to a physical microphone.
internal sealed class CaptureMonitor : IDisposable {
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly AutoResetEvent changed=new AutoResetEvent(false);
    readonly Demand demand=new Demand();
    readonly List<ISession> sessions=new List<ISession>();
    readonly uint ownPid=GetCurrentProcessId();
    IDevice device;
    IManager manager;
    CaptureNotifications notifications;
    long nextAttempt,refreshAt;
    bool disposed;

    readonly SessionEvents events;
    public CaptureMonitor(){events=new SessionEvents(changed);}

    // WASAPI can report creation before the new client actually calls Start.
    // Wake on that notification and briefly sample more often. Existing clients
    // can stop and start without triggering a new-session notification.
    long fastUntil;
    public void WaitForChange(){
        int timeout=clock.ElapsedMilliseconds<fastUntil?15:
            manager!=null && sessions.Count==0?250:100;
        if(changed.WaitOne(timeout))fastUntil=clock.ElapsedMilliseconds+250;
    }

    // -1 unavailable, 0 idle, 1 capturing or within the release grace period.
    public int Poll(){
        long now=clock.ElapsedMilliseconds;
        if(disposed || now<nextAttempt)return -1;
        try{
            if(manager==null){
                if(Thread.CurrentThread.GetApartmentState()!=ApartmentState.MTA)
                    return -1;
                device=FindCable();
                if(device==null){
                    nextAttempt=now+2000;
                    return -1;
                }
                Guid iid=typeof(IManager).GUID;
                object result;
                device.Activate(ref iid,23,IntPtr.Zero,out result);
                manager=(IManager)result;
                notifications=new CaptureNotifications(changed);
                manager.RegisterSessionNotification(notifications);
                refreshAt=0;
            }
            uint state;
            device.GetState(out state);
            if(state!=1)throw new InvalidOperationException("Capture endpoint unavailable");
            // Enumerate once after registration (GetCount enables notifications).
            // A slow rescan also repairs any lost creation callbacks.
            if(now>=refreshAt){
                Refresh();
                refreshAt=now+15000;
            }
            object pending;
            while((pending=notifications.Take(false))!=null)Track(pending);
            bool active=false;
            for(int i=sessions.Count-1;i>=0;i--){
                ISession session=sessions[i];
                int current;
                session.GetState(out current);
                if(current==2){ // AudioSessionStateExpired
                    sessions.RemoveAt(i);
                    ReleaseSession(session);
                }else if(current==1){
                    uint pid;
                    session.GetProcessId(out pid);
                    if(pid!=0 && pid!=ownPid)active=true;
                }
            }
            return demand.Update(active,now);
        }catch(Exception ex){
            Debug.WriteLine(ex);
#if CAPTURE_TEST
            Console.Error.WriteLine(ex);
#endif
            Close();
            nextAttempt=clock.ElapsedMilliseconds+2000;
            return -1;
        }
    }

    internal sealed class Demand {
        long until;
        internal int Update(bool active,long now){
            if(active)until=now+2000;
            return now<until?1:0;
        }
        internal void Reset(){until=0;}
    }

    void Track(object value){
        try{
            ISession session=(ISession)value;
            if(sessions.Contains(session))return;
            // Existing WASAPI clients may Start without creating a new session.
            try{session.RegisterAudioSessionNotification(events);}catch(COMException){}
            sessions.Add(session);
            value=null;
        }finally{Release(value);}
    }

    void Refresh(){
        ISessions list=null;
        try{
            manager.GetSessionEnumerator(out list);
            int count;
            list.GetCount(out count);
            ClearSessions();
            for(int i=0;i<count;i++){
                object session;
                list.GetSession(i,out session);
                Track(session);
            }
        }finally{Release(list);}
    }

    void ReleaseSession(ISession session){
        try{session.UnregisterAudioSessionNotification(events);}catch(COMException){}
        Release(session);
    }
    void ClearSessions(){
        foreach(ISession session in sessions)ReleaseSession(session);
        sessions.Clear();
    }
    void Close(){
        demand.Reset();
        if(notifications!=null){
            try{manager.UnregisterSessionNotification(notifications);}catch(Exception){}
            object pending;
            while((pending=notifications.Take(true))!=null)Release(pending);
            notifications=null;
        }
        ClearSessions();
        Release(manager);manager=null;
        Release(device);device=null;
    }
    public void Dispose(){
        if(disposed)return;
        disposed=true;
        Close();
        changed.Dispose();
    }
    static void Release(object value){
        // A callback and a snapshot can share an RCW. Balance only our own ref.
        if(value!=null)try{Marshal.ReleaseComObject(value);}catch(InvalidComObjectException){}
    }

    internal static bool IsCable(string name,string adapter,bool render=false){
        if(!String.Equals(name,render?"CABLE Input":"CABLE Output",StringComparison.OrdinalIgnoreCase) || adapter==null)return false;
        // Windows may prepend an instance number when a driver is reinstalled.
        int i=0;
        while(i<adapter.Length && adapter[i]>='0' && adapter[i]<='9')i++;
        if(i>0 && adapter.Substring(i).StartsWith("- ",StringComparison.Ordinal))adapter=adapter.Substring(i+2);
        return String.Equals(adapter,"VB-Audio Virtual Cable",StringComparison.OrdinalIgnoreCase);
    }

    internal static IDevice FindCable(bool render=false){
        IDevices devices=null;
        ICollection list=null;
        IDevice selected=null;
        try{
            devices=(IDevices)new DeviceEnumerator();
            devices.EnumAudioEndpoints(render?0:1,1,out list); // eRender or eCapture, active only
            uint count;
            list.GetCount(out count);
            for(uint i=0;i<count;i++){
                IDevice item=null;
                IProperties properties=null;
                try{
                    list.Item(i,out item);
                    item.OpenPropertyStore(0,out properties);
                    string name=Property(properties,"A45C254E-DF1C-4EFD-8020-67D146A850E0",2); // DeviceDesc
                    string adapter=Property(properties,"026E516E-B814-414B-83CD-856D6FEF4822",2); // DeviceInterface_FriendlyName
                    if(!IsCable(name,adapter,render))continue;
                    if(selected!=null)return null; // Never guess between multiple drivers.
                    selected=item;
                    item=null;
                }finally{Release(properties);Release(item);}
            }
            IDevice result=selected;
            selected=null;
            return result;
        }finally{Release(selected);Release(list);Release(devices);}
    }

    static string Property(IProperties properties,string guid,uint id){
        Key key=new Key{format=new Guid(guid),id=id};
        Variant value=new Variant();
        try{
            properties.GetValue(ref key,out value);
            return value.type==31?Marshal.PtrToStringUni(value.text):null; // VT_LPWSTR
        }finally{PropVariantClear(ref value);}
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Key { public Guid format; public uint id; }
    [StructLayout(LayoutKind.Explicit,Size=24)]
    internal struct Variant { [FieldOffset(0)] public ushort type; [FieldOffset(8)] public IntPtr text; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Variant value);
    [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();

    // Only used methods have complete signatures. The remaining declarations
    // preserve the native vtable order from mmdeviceapi.h and audiopolicy.h.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class DeviceEnumerator {}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices {
        void EnumAudioEndpoints(int flow,uint mask,out ICollection devices);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICollection {
        void GetCount(out uint count);
        void Item(uint index,out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice {
        void Activate(ref Guid iid,uint context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint mode,out IProperties properties);
        void GetId();
        void GetState(out uint state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IProperties {
        void GetCount();
        void GetAt();
        void GetValue(ref Key key,out Variant value);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        void GetSessionEnumerator(out ISessions sessions);
        void RegisterSessionNotification(IAudioSessionNotification callback);
        void UnregisterSessionNotification(IAudioSessionNotification callback);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions {
        void GetCount(out int count);
        void GetSession(int index,[MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISession { // IAudioSessionControl2
        void GetState(out int state);
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification(ISessionEvents callback);
        void UnregisterAudioSessionNotification(ISessionEvents callback);
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        void GetProcessId(out uint pid);
    }
}
