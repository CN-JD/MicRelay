package local.mic.relay;

/** One writer for audio, two independent inputs: phone controls and PC demand. */
final class StreamPolicy {
    static final int UNKNOWN=-1, IDLE=0, ACTIVE=1, UNSUPPORTED=2;

    static final class Plan {
        final boolean smart, muted, compatible;
        final int epoch, demand;
        Plan(boolean smart, boolean muted, boolean compatible, int epoch, int demand){
            this.smart=smart;
            this.muted=muted;
            this.compatible=compatible;
            this.epoch=epoch;
            this.demand=demand;
        }
        boolean monitor(){return smart && !muted && compatible;}
        boolean record(){return !muted && (!smart || (compatible && demand==ACTIVE));}
    }

    // A new plan invalidates the previous capture loop, including any pre-roll.
    private volatile Plan current;
    StreamPolicy(boolean smart){
        current=new Plan(smart,false,false,0,UNKNOWN);
    }
    Plan plan(){return current;}

    synchronized void configure(boolean smart, boolean muted, boolean compatible){
        Plan p=current;
        if(smart==p.smart && muted==p.muted && compatible==p.compatible)return;
        current=new Plan(smart,muted,compatible,(p.epoch+1)&255,UNKNOWN);
        notifyAll();
    }
    synchronized void setSmart(boolean smart){
        configure(smart,current.muted,current.compatible);
    }
    synchronized void mute(boolean muted){
        configure(current.smart,muted,current.compatible);
    }
    synchronized void enableMonitor(){
        configure(current.smart,current.muted,true);
    }
    // A new transport must ask the PC again. Preserve only the user's controls
    // and the capability negotiated when they approved this session.
    synchronized void transportLost(){
        Plan p=current;
        current=new Plan(p.smart,p.muted,p.compatible,(p.epoch+1)&255,UNKNOWN);
        notifyAll();
    }
    synchronized void demand(int epoch,int demand){
        Plan p=current;
        // Late packets from before a mode change or manual mute cannot restart capture.
        if(!p.monitor() || epoch!=p.epoch || demand==p.demand || demand<IDLE || demand>UNSUPPORTED)return;
        current=new Plan(true,false,true,epoch,demand);
        notifyAll();
    }
    synchronized void pause(Plan p,int millis) throws InterruptedException {
        if(current==p)wait(millis);
    }
}
