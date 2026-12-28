using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

class CaptureMonitorTest {
    static void Check(bool condition,string message){
        if(!condition)throw new Exception(message);
    }
    static void Rules(){
        const string driver="VB-Audio Virtual Cable";
        Check(CaptureMonitor.IsCable("CABLE Output",driver),"base driver");
        Check(CaptureMonitor.IsCable("Cable Output","2- "+driver),"numbered instance");
        Check(!CaptureMonitor.IsCable("CABLE Input",driver),"playback device");
        Check(!CaptureMonitor.IsCable("CABLE Output 16 Ch",driver),"16-channel output");
        Check(!CaptureMonitor.IsCable("CABLE Output",driver+" 16 Ch"),"16-channel driver");
        Check(!CaptureMonitor.IsCable("CABLE Output","Unrelated"),"renamed physical mic");
        Check(!CaptureMonitor.IsCable(null,null),"missing properties");
        var demand=new CaptureMonitor.Demand();
        Check(demand.Update(false,0)==0,"initial idle must not briefly activate");
        Check(demand.Update(true,100)==1,"capture");
        Check(demand.Update(false,2099)==1,"release grace");
        Check(demand.Update(true,2100)==1,"rapid restart");
        Check(demand.Update(false,4099)==1 && demand.Update(false,4100)==0,"grace refreshed");
        demand.Update(true,5000);
        demand.Reset();
        Check(demand.Update(false,5001)==0,"no stale demand on recovery");
        var stopped=new CaptureMonitor();
        stopped.Dispose();stopped.Dispose();
        Check(stopped.Poll()==-1,"disposed");
    }

    // Optional live test. Only opens the matched virtual capture endpoint in
    // shared mode. Never requests a capture buffer, reads PCM or changes settings.
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient {
        void Initialize(int mode,uint flags,long duration,long period,IntPtr format,IntPtr session);
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod();
        void Start();
        void Stop();
    }
    static void VirtualClient(Action during){
        CaptureMonitor.IDevice endpoint=CaptureMonitor.FindCable();
        Check(endpoint!=null,"one active CABLE Output required");
        object client=null;
        IntPtr format=IntPtr.Zero;
        try{
            Guid iid=typeof(IAudioClient).GUID;
            endpoint.Activate(ref iid,23,IntPtr.Zero,out client);
            IAudioClient audio=(IAudioClient)client;
            audio.GetMixFormat(out format);
            audio.Initialize(0,0,1000000,0,format,IntPtr.Zero);
            audio.Start();
            try{during();}
            finally{audio.Stop();}
        }finally{
            Marshal.FreeCoTaskMem(format);
            if(client!=null)Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(endpoint);
        }
    }

    static void Integration(){
        // A disconnected tray/window cannot start a phone. Skip any live relay
        // connection, including receivers running under a versioned filename.
        foreach(var link in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            Check(link.RemoteEndPoint.Port!=42861 || link.State!=TcpState.Established,
                  "disconnect MicRelay before testing");
        using(var monitor=new CaptureMonitor()){
            int initial=monitor.Poll();
            Check(initial==0,"requires idle CABLE Output, got "+initial);
            VirtualClient(()=>{
                for(int i=0;i<6;i++){
                    monitor.WaitForChange();
                    Check(monitor.Poll()==0,"own capture must be ignored");
                }
            });
            var options=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--virtual-client");
            options.UseShellExecute=false;
            options.CreateNoWindow=true;
            using(Process client=Process.Start(options)){
                bool detected=false;
                while(!client.HasExited){
                    int state=monitor.Poll();
                    Check(state>=0,"monitor unavailable");
                    if(state==1 && !detected){
                        detected=true;
                        using(var late=new CaptureMonitor())
                            Check(late.Poll()==1,"already running capture");
                    }
                    monitor.WaitForChange();
                }
                Check(client.ExitCode==0 && detected,"new session callback");
            }
            Check(monitor.Poll()==1,"grace on external stop");
            Thread.Sleep(2200);
            Check(monitor.Poll()==0,"idle after release");
        }
    }
    [MTAThread] static int Main(string[] args){
        try{
            if(args.Length>0 && args[0]=="--virtual-client"){
                VirtualClient(()=>Thread.Sleep(1200));
                return 0;
            }
            Rules();
            Console.WriteLine("Capture monitor rules passed");
            if(args.Length>0 && args[0]=="--observe"){
                using(var monitor=new CaptureMonitor()){
                    for(int i=0;i<10;i++){
                        int state=monitor.Poll();
                        Check(state>=0,"cannot inspect CABLE Output");
                        Console.WriteLine("Capture demand "+state);
                        Thread.Sleep(100);
                    }
                }
            }
            if(args.Length>0 && args[0]=="--virtual"){
                Integration();
                Console.WriteLine("VB-CABLE capture sessions passed");
            }
            return 0;
        }catch(Exception ex){
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
