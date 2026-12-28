using System;
using System.Threading;
using System.Runtime.InteropServices;

// Port of WrenAudio v0.1.2's event-driven microphone renderer and PI
// controller (wasapi_backend.rs, MIT). MicRelay's source is mono 16 kHz.
// Frame storage and the conversion buffer are allocated once per connection.
internal sealed class EventRender : IDisposable {
    [ComImport,Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient3 {
        void Initialize();
        void GetBufferSize(out uint frames);
        void GetStreamLatency();
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported();
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid id,[MarshalAs(UnmanagedType.IUnknown)] out object service);
        void IsOffloadCapable();
        void SetClientProperties();
        void GetBufferSizeLimits();
        void GetSharedModeEnginePeriod(IntPtr format,out uint normal,out uint fundamental,out uint min,out uint max);
        void GetCurrentSharedModeEnginePeriod();
        void InitializeSharedAudioStream(uint flags,uint period,IntPtr format,IntPtr session);
    }
    [ComImport,Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRender {
        void GetBuffer(uint frames,out IntPtr buffer);
        void ReleaseBuffer(uint frames,uint flags);
    }
    [DllImport("avrt.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr AvSetMmThreadCharacteristics(string task,ref uint id);
    [DllImport("avrt.dll")]
    static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

    readonly object sync=new object();
    readonly AutoResetEvent tick=new AutoResetEvent(false);
    readonly short[] samples=new short[4096];
    const int Mask=4095;
    int head,length,rate,channels;
    double fraction,integral,smoothed=0.015;
    uint capacity;
    float[] mix;
    IAudioClient3 client;
    IRender sink;
    Thread thread;
    bool started,ending,drain;
    Exception fault;
    public int Trimmed,Underruns;
    public int TargetMs {get;private set;}

    public static EventRender Open(){
        var output=new EventRender();
        try{
            output.Setup();
            return output;
        }catch(Exception){output.Dispose();return null;}
    }

    void Setup(){
        var endpoint=CaptureMonitor.FindCable(true);
        if(endpoint==null)throw new InvalidOperationException();
        object instance;
        Guid iid=typeof(IAudioClient3).GUID;
        try{endpoint.Activate(ref iid,23,IntPtr.Zero,out instance);}
        finally{Marshal.ReleaseComObject(endpoint);}
        client=(IAudioClient3)instance;
        IntPtr format;
        client.GetMixFormat(out format);
        try{
            int tag=(ushort)Marshal.ReadInt16(format),bits=Marshal.ReadInt16(format,14);
            channels=Marshal.ReadInt16(format,2);
            rate=Marshal.ReadInt32(format,4);
            if(tag==65534 && Marshal.ReadInt16(format,16)>=22)tag=Marshal.ReadInt32(format,24);
            if(tag!=3 || bits!=32 || channels<1 || channels>8 || rate<16000 || rate>192000 ||
                Marshal.ReadInt16(format,12)!=channels*4)throw new NotSupportedException();
            uint normal,step,min,max;
            client.GetSharedModeEnginePeriod(format,out normal,out step,out min,out max);
            client.InitializeSharedAudioStream(0x40000,min,format,IntPtr.Zero);
        }finally{Marshal.FreeCoTaskMem(format);}
        client.SetEventHandle(tick.SafeWaitHandle.DangerousGetHandle());
        client.GetBufferSize(out capacity);
        if(capacity==0 || capacity>rate/25)throw new NotSupportedException();
        iid=typeof(IRender).GUID;
        client.GetService(ref iid,out instance);
        sink=(IRender)instance;
        mix=new float[capacity*channels];
        TargetMs=Math.Max(30,(int)Math.Ceiling(1000.0*capacity/rate)+10);
        thread=new Thread(Run){IsBackground=true,Name="MicRelay WASAPI"};
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    void Run(){
        uint id=0;
        IntPtr handle=AvSetMmThreadCharacteristics("Audio",ref id);
        try{
            while(true){
                tick.WaitOne();
                lock(sync){
                    if(ending)return;
                    if(!started)continue;
                    Fill();
                }
            }
        }catch(Exception error){lock(sync){fault=error;}}
        finally{if(handle!=IntPtr.Zero)AvRevertMmThreadCharacteristics(handle);}
    }

    void Fill(){
        uint pending;
        client.GetCurrentPadding(out pending);
        if(pending>=capacity)return;
        int need=(int)(capacity-pending);
        if(drain && length==0){
            if(pending==0)Reset();
            return;
        }
        double dt=(double)need/rate;
        double remaining=length/16000.0-dt;
        smoothed+=(1.0-Math.Exp(-dt/0.25))*(remaining-smoothed);
        double error=smoothed-0.015;
        integral=Math.Max(-0.005,Math.Min(0.005,integral+0.20*error*dt));
        double limit=Math.Abs(error)>0.020?0.015:0.005;
        double stride=(16000.0/rate)*(1.0+Math.Max(-limit,Math.Min(limit,0.55*error+integral)));
        int written=0;
        while(written<need && length>0){
            int next=length>1?(head+1)&Mask:head;
            float x=(float)((samples[head]+(samples[next]-samples[head])*fraction)/32768.0);
            for(int c=0;c<channels;c++)mix[written*channels+c]=c<2?x:0;
            written++;
            fraction+=stride;
            int advance=Math.Min((int)fraction,length);
            head=(head+advance)&Mask;length-=advance;fraction-=advance;
        }
        if(written<need)Array.Clear(mix,written*channels,(need-written)*channels);
        IntPtr dest;
        sink.GetBuffer((uint)need,out dest);
        try{if(written>0)Marshal.Copy(mix,0,dest,need*channels);}
        finally{sink.ReleaseBuffer((uint)need,written>0?0u:2u);}
        if(written<need && !drain){
            Underruns++;
            drain=true; // let the last partial frame reach the endpoint
        }
    }
    void Start(){
        if(started || length==0)return;
        started=true;
        Fill();
        client.Start();
    }
    void Reset(){
        if(started){client.Stop();client.Reset();}
        started=drain=false;head=length=0;fraction=integral=0;smoothed=0.015;
        Array.Clear(samples,0,samples.Length);
    }
    internal void Write(byte[] input){
        lock(sync){
            if(fault!=null)throw new InvalidOperationException("声卡输出中断，请重新连接。",fault);
            drain=false;
            if(length+input.Length/2>2240){
                int discard=length-480;
                head=(head+discard)&Mask;length-=discard;Trimmed+=(discard+159)/160;
            }
            for(int i=0;i<input.Length;i+=2)
                samples[(head+length++)&Mask]=(short)(input[i]|input[i+1]<<8);
            if(!started && length>=TargetMs*16)Start();
        }
    }
    internal void Quiet(){lock(sync){drain=true;Start();}}
    internal void Flush(){lock(sync){Reset();}}
    public void Dispose(){
        lock(sync){ending=true;tick.Set();}
        if(thread!=null && thread.IsAlive)thread.Join();
        try{if(started)client.Stop();}catch(COMException){}
        if(sink!=null)Marshal.ReleaseComObject(sink);
        if(client!=null)Marshal.ReleaseComObject(client);
        tick.Dispose();
    }
}
