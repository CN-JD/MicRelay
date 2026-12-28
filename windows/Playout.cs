using System;

// Based on the timing estimator in WrenAudio v0.1.2 jitter.rs (MIT, see
// licenses/WrenAudio-MIT.txt). Our TLS transport is ordered. Use the device
// queue itself as the jitter buffer instead of adding a second playback clock.
internal sealed class Playout {
    public int FrameMs { get; private set; }
    public int Target { get; private set; }
    // Allow one extra burst (e.g. 60 ms of coalesced TCP reads) beyond the
    // re-prime target. This is a backlog ceiling, not a startup delay.
    public int Capacity { get { return FrameMs==10?14:7; } }
    public double Jitter { get; private set; }
    public int Trimmed { get; private set; }
    public int Underruns { get; private set; }
    public bool Playing { get; private set; }
    long previous=-1;
    int skip;
    bool recovering;

    public void Reset(){
        FrameMs=0;
        Playing=false;
        Target=0;
        Jitter=0;
        previous=-1;
        skip=0;
        recovering=false;
    }

    // A quiet marker explicitly ends a talk burst. Don't let the silence
    // or the pre-roll packets sent together after it inflate the estimate.
    public void Quiet(){previous=-1;skip=FrameMs==10?5:4;recovering=false;}

    // Called before submitting a frame. Return how many old queued buffers
    // to discard when a delayed network read delivers an excessive backlog.
    public int Arrive(int duration,long now,int queued){
        if(duration!=10 && duration!=20)throw new ArgumentOutOfRangeException("duration");
        if(FrameMs!=0 && FrameMs!=duration)throw new InvalidOperationException("音频帧长发生变化。");
        FrameMs=duration;
        if(previous>=0 && skip==0){
            double error=Math.Abs(now-previous-FrameMs);
            Jitter+=(Math.Min(error,80)-Jitter)/(error>Jitter?8:32);
        }else if(previous>=0 && skip>0)skip--;
        if(Playing && queued==0){
            Playing=false;
            if(previous>=0){
                Underruns++;
                recovering=true;
            }
        }
        previous=now;
        // Shared-mode WASAPI may consume multiple packets on one engine tick.
        Target=FrameMs==20?3:Math.Max(4,Math.Min(6,(int)Math.Ceiling((15+4*Jitter)/FrameMs)));
        if(queued<Capacity)return 0;
        int trim=queued-Target+1;
        Trimmed+=trim;
        Playing=false;
        recovering=false;
        return trim;
    }
    public bool Start(int queued,bool drain){
        // A delayed read is often immediately followed by its backlog. Add
        // reserve gradually, instead of adding an entire target on each stall.
        int needed=recovering?Math.Min(4,Target):Target;
        if(Playing || queued==0 || (!drain && queued<needed))return false;
        Playing=true;
        recovering=false;
        return true;
    }
}
