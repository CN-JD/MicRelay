using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

// Bind only exports from the verified in-process resource, never a DLL on PATH.
internal static class Wren {
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr module,string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate IntPtr Open(int id,byte[] secret);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void One(IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Udp(IntPtr state,byte[] packet,long ms);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Tcp(IntPtr state,int seq,byte[] block,long ms);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Pop(IntPtr state,[Out] byte[] block,[Out] int[] stats);
    internal static readonly Open New;
    internal static readonly One Close,Quiet;
    internal static readonly Udp Datagram;
    internal static readonly Tcp Mirror;
    internal static readonly Pop Play;
    static Wren(){
        try{
            var dll=OpusDecoder.LoadBundled("media.dll");
            if(dll==IntPtr.Zero)return;
            Close=(One)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_close"),typeof(One));
            Quiet=(One)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_quiet"),typeof(One));
            Datagram=(Udp)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_udp"),typeof(Udp));
            Mirror=(Tcp)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_tcp"),typeof(Tcp));
            Play=(Pop)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_pop"),typeof(Pop));
            New=(Open)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"media_open"),typeof(Open));
        }catch(Exception){ /* PCM over TLS remains available. */ }
    }
}

// The socket is reserved at handshake. No worker, key or playout timer in standby.
// One lock serializes native queue access, including disposal at a capture boundary.
internal sealed class Media : IDisposable {
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    readonly Link link;
    readonly Cable cable;
    readonly object sync=new object();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly byte[] frame=new byte[320];
    readonly int[] stats=new int[3];
    Socket socket;
    Thread worker;
    IntPtr handle;
    int generation;
    long due,last,activity;
    bool ready,failed,quiet,stopped;
    int floor;
    CaptureControl control;
    public int Port {get{return socket==null?0:((IPEndPoint)socket.LocalEndPoint).Port;}}
    public Media(Link owner,Cable output,IPAddress local){
        link=owner;cable=output;
        if(Wren.New==null)return;
        try{
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            socket.Bind(new IPEndPoint(local,0));
            socket.ReceiveBufferSize=65536;
        }catch(SocketException){
            if(socket!=null)socket.Close();
            socket=null;
        }
    }
    public void Start(CaptureControl channel,int id,int port,byte[] secret){
        Stop(false);
        if(socket==null || port==0)throw new InvalidDataException("无效的音频端口。");
        generation=id;control=channel;floor=0;
        handle=Wren.New(id,secret);
        if(handle==IntPtr.Zero)throw new IOException("无法初始化音频解密。");
        stopped=quiet=failed=ready=false;
        due=-1;last=activity=clock.ElapsedMilliseconds;
        try{
            // Open the return path through a stateful LAN firewall. No audio or key.
            if(!IPAddress.IsLoopback(link.Address))socket.SendTo(new byte[]{77,82,49,55},new IPEndPoint(link.Address,port));
        }catch(SocketException){}
        worker=new Thread(Receive){IsBackground=true,Name="MicRelay UDP playout"};
        worker.Start();
    }
    public void Mirror(int seq,byte[] data){
        lock(sync){
            if(handle==IntPtr.Zero)throw new InvalidDataException("未协商音频流。");
            long now=clock.ElapsedMilliseconds;
            if(seq>=floor && Wren.Mirror(handle,seq,data,now)>0)Arrived(now);
        }
    }
    void Arrived(long now){
        if(quiet || due<0){due=now;quiet=false;}
        activity=now;
        Monitor.PulseAll(sync);
    }
    public void Quiet(int nextSequence){
        lock(sync){
            if(handle==IntPtr.Zero)throw new InvalidDataException("未协商音频流。");
            quiet=true;floor=nextSequence;
            // Publish quiet only after the last received frames are in the
            // endpoint. No old playout task can cross a demand transition.
            FinishBurst();
            due=-1;
            cable.Quiet();
        }
    }
    void FinishBurst(){
        Wren.Quiet(handle);
        int outcome;
        while((outcome=Wren.Play(handle,frame,stats))!=0){
            link.NetworkTrimmed+=stats[2];
            if(outcome==2)link.Concealed++;
            link.Play(frame,320,cable,0);
        }
    }
    void Receive(){
        bool timer=timeBeginPeriod(1)==0;
        var buf=new byte[349];
        EndPoint source=new IPEndPoint(IPAddress.Any,0);
        try{
            for(;;){
                int wait;
                lock(sync){
                    if(stopped)return;
                    long now=clock.ElapsedMilliseconds;
                    wait=due<0?10:(int)Math.Max(0,Math.Min(10,due-now));
                    if(!ready && !failed && due<0 && !quiet){
                        // First frames also arrive reliably. Wake immediately on
                        // the mirror, even when the LAN drops UDP probes.
                        Monitor.Wait(sync,40);
                        continue;
                    }
                    if(quiet && due<0){
                        // Each new talk burst is mirrored over TLS. A quiet
                        // microphone needs no 10 ms polling on either end.
                        if(timer){timeEndPeriod(1);timer=false;}
                        Monitor.Wait(sync);
                        continue;
                    }
                    if(!timer)timer=timeBeginPeriod(1)==0;
                }
                bool confirm=false,disable=false;
                try{
                    if(socket.Poll(wait*1000,SelectMode.SelectRead)){
                        int n=socket.ReceiveFrom(buf,ref source);
                        if(n==348 && ((IPEndPoint)source).Address.Equals(link.Address)){
                            lock(sync){
                                if(stopped)return;
                                long now=clock.ElapsedMilliseconds;
                                int seq=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(buf,4));
                                int accepted=seq<floor?-1:Wren.Datagram(handle,buf,now);
                                if(accepted>=0){
                                    if(!ready && !failed){ready=true;confirm=true;link.Udp=true;}
                                    if(accepted>0)Arrived(now);
                                    if(accepted>0 || confirm)last=now;
                                }
                            }
                        }
                    }
                }catch(SocketException){if(!failed){failed=true;disable=true;}else Thread.Sleep(5);}
                lock(sync){
                    if(stopped)return;
                    long now=clock.ElapsedMilliseconds;
                    if(ready && !failed && !quiet && now-Math.Max(last,activity)>110){
                        failed=true;disable=true;
                    }
                    if(due>=0 && now>=due){
                        int count=0;
                        do{
                            int kind=Wren.Play(handle,frame,stats);
                            if(kind==0){
                                due=stats[1]==0?-1:now+2;
                                break;
                            }
                            link.NetworkTrimmed+=stats[2];
                            if(kind==2)link.Concealed++;
                            link.Play(frame,320,cable,stats[0]);
                            due+=10;
                            if(++count>=8){due=now+10;break;}
                        }while(due<=now);
                    }
                }
                if(confirm || disable)control.MediaStatus(generation,confirm && !disable);
            }
        }catch(Exception){
            lock(sync){if(!stopped)control.Abort();}
        }finally{if(timer)timeEndPeriod(1);}
    }
    public void Stop(bool drain){
        lock(sync){stopped=true;Monitor.PulseAll(sync);}
        if(worker!=null){worker.Join();worker=null;}
        lock(sync){
            if(handle!=IntPtr.Zero){
                try{
                    if(drain)FinishBurst();
                }finally{Wren.Close(handle);handle=IntPtr.Zero;}
            }
            link.Udp=false;
        }
    }
    public void Dispose(){
        Stop(false);
        if(socket!=null)socket.Close();
    }
}
