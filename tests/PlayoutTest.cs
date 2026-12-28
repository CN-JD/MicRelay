using System;

static class PlayoutTest {
    static void Check(bool ok,string reason){
        if(!ok){Console.Error.WriteLine(reason);Environment.Exit(1);}
    }
    static int FirstPlay(int ms){
        var p=new Playout();
        for(int i=0;i<8;i++){
            Check(p.Arrive(ms,i*ms,i)==0,"Dropped during startup");
            if(p.Start(i+1,false))return (i+1)*ms;
        }
        throw new Exception("Never started");
    }
    static void Main(){
        Check(FirstPlay(20)==60,"20 ms compatibility startup");
        Check(FirstPlay(10)==40,"10 ms startup");
        var p=new Playout();
        p.Arrive(10,0,0);
        Check(!p.Start(1,false),"Insufficient data");
        p.Arrive(10,10,1);
        Check(!p.Start(2,false),"WASAPI engine needs a reserve frame");
        p.Arrive(10,20,2);
        Check(!p.Start(3,false),"Keep a fourth frame for shared mode");
        p.Arrive(10,30,3);
        Check(p.Start(4,false),"Normal startup");
        p.Arrive(10,105,0);
        Check(p.Underruns==1 && p.Target>4,"Underflow should increase depth");
        Check(!p.Start(1,false),"Immediate restart loses the jitter reserve");
        int high=p.Target;
        for(int i=0;i<240;i++)p.Arrive(10,115+i*10,1);
        Check(p.Target==4,"Failed to recover latency");
        Check(p.Start(4,false),"Recovered startup");
        p.Quiet();
        for(int i=0;i<4;i++)p.Arrive(10,50000,i);
        Check(p.Underruns==1 && p.Target==4,"Quiet gap or pre-roll counted as jitter");
        Check(p.Start(4,false),"No playback after quiet");
        Check(p.Arrive(10,50010,9)==0,"One late burst must not discard new speech");
        int trim=p.Arrive(10,50020,14);
        Check(trim>0 && 14-trim+1==p.Target && p.Trimmed==trim,"Wrong trim size");
        Check(p.Start(14-trim+1,false),"No playback after overflow");
        p.Reset();
        Check(!p.Playing && p.FrameMs==0 && p.Jitter==0,"Flush must clear old timing");
        p.Arrive(10,0,0);
        Check(p.Start(1,true),"Last short burst stranded");
        Console.WriteLine("PASS: ideal startup 60 -> 40 ms; jitter target 40 -> "+(10*high)+" -> 40 ms; trim "+trim+" frames");
    }
}
