using System;
using System.Diagnostics;
using System.Threading;
using System.Net;
using System.Net.NetworkInformation;

// Feed the same non-speech marker through the previous and current output
// code. All timestamps come from Windows QueryPerformanceCounter.
static class RenderProbe {
    [MTAThread] static int Main(){
        foreach(var conn in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            if(conn.RemoteEndPoint.Port==42861 && conn.State==TcpState.Established)return 1;
        using(var monitor=new CaptureMonitor())if(monitor.Poll()!=0)return 2;
        Console.WriteLine("idle");
        string command;
        while((command=Console.ReadLine())!=null){
            bool classic=command=="classic", queued=command=="queued";
            using(var old=classic?new WaveCable():null)
            using(var current=classic?null:new Cable(command!="v16"))
            using(var media=queued?new Media(new Link{Address=IPAddress.Loopback},current,IPAddress.Loopback):null){
                if(!classic && !current.SupportsFast)return 3;
                if((command=="fast" || queued) && !current.EventDriven)return 4;
                if(queued)media.Start(null,1,1,new byte[32]);
                int ms=classic?20:10;
                byte[][] blocks=new byte[260/ms][];
                for(int f=0;f<blocks.Length;f++){
                    byte[] block=blocks[f]=new byte[32*ms];
                    for(int i=0;i<block.Length/2;i++){
                        double t=(i+f*ms*16)/16000.0;
                        if(t>=0.12)break;
                        double phase=2*Math.PI*(550*t+2200*t*t/0.24);
                        double envelope=0.5-0.5*Math.Cos(2*Math.PI*t/0.12);
                        int sample=(int)(3276*envelope*Math.Sin(phase));
                        block[2*i]=(byte)sample;block[2*i+1]=(byte)(sample>>8);
                    }
                }
                if(current!=null)current.Flush();
                else old.Flush();
                long start=Stopwatch.GetTimestamp();
                for(int i=0;i<blocks.Length;i++){
                    long due=start+(long)i*ms*Stopwatch.Frequency/1000;
                    while(Stopwatch.GetTimestamp()<due)Thread.SpinWait(50);
                    if(queued)media.Mirror(i,blocks[i]);
                    else if(current!=null)current.Write(blocks[i]);
                    else old.Write(blocks[i]);
                }
                if(queued)media.Quiet(blocks.Length);
                else if(current!=null)current.Quiet();
                Thread.Sleep(175);
                Console.WriteLine(start+" "+Stopwatch.Frequency+" "+(classic?0:current.Trimmed)+" "+(classic?0:current.Underruns));
            }
        }
        return 0;
    }
}
