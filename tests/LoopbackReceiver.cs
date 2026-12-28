using System;
using System.Net;
using System.Threading;

// Link.cs runs unchanged. By default simulate Windows capture demand and
// discard PCM. Only the explicit virtual-cable test uses real audio I/O.
#if !REAL_CABLE
sealed class CaptureMonitor : IDisposable {
    public static volatile int Demand;
    public int Poll(){return Demand;}
    public void WaitForChange(){Thread.Sleep(100);}
    public void Dispose(){}
}
sealed class Cable : IDisposable {
    public bool EventDriven { get { return false; } }
    public bool SupportsFast { get { return true; } }
    public void Flush(){}
    public void Quiet(){}
    public int BufferMs { get {return 0;} }
    public int Trimmed { get {return 0;} }
    public int Underruns { get {return 0;} }
    public void Write(byte[] block){}
    public void Dispose(){}
}
#endif
class LoopbackReceiver {
    static volatile string state="connecting";
    static void Main(string[] args){
        var link=new Link{Address=IPAddress.Loopback,Preference=(AudioProfile)Enum.Parse(typeof(AudioProfile),args.Length==0?"Fast":args[0])};
        if(args.Length>1){link.Remember=true;Trust.UseTestFile(args[1]);}
        link.Show=(mode,value)=>{
            if(mode=="end")Console.Error.WriteLine(value);
            state=mode=="pair"?"pair:"+value:mode;
        };
        Thread worker=new Thread(link.Run){IsBackground=true};
        worker.Start();
        string line;
        while((line=Console.ReadLine())!=null){
            if(line=="port" || line=="loss"){
                Console.WriteLine(link.Frames+" "+(line=="port"?link.LocalPort:link.Concealed));
                continue;
            }
            if(line=="transport"){
                Console.WriteLine(link.Frames+" "+(link.Udp?"UDP":"TCP"));
                continue;
            }
            if(line=="stats"){
                Console.WriteLine(link.Frames+" "+link.Format+","+Interlocked.Read(ref link.AudioBytes)+","+link.BufferMs+","+link.Trimmed+","+link.Underruns);
                continue;
            }
            if(line=="approve")link.Confirmed=true;
            else if(line=="cancel")link.Cancel();
#if !REAL_CABLE
            else if(line!="get")CaptureMonitor.Demand=int.Parse(line);
#endif
            Console.WriteLine(link.Frames+" "+state);
        }
        link.Cancel();
        worker.Join(2000);
    }
}
