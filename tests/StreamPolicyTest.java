package local.mic.relay;

import static local.mic.relay.StreamPolicy.*;

/** Standalone state transitions for the phone controls and PC demand channel. */
public final class StreamPolicyTest {
    private static void check(boolean ok, String message) {
        if (!ok) throw new AssertionError(message);
    }

    private static void expect(StreamPolicy policy, boolean monitor, boolean record,
                               int demand, String message) {
        Plan plan = policy.plan();
        check(plan.monitor() == monitor && plan.record() == record && plan.demand == demand,
              message + " (monitor=" + plan.monitor() + ", record=" + plan.record()
              + ", demand=" + plan.demand + ")");
    }

    private static void ignored(StreamPolicy policy, int epoch, int demand) {
        Plan before = policy.plan();
        policy.demand(epoch, demand);
        check(policy.plan() == before, "unexpected plan change for " + epoch + "/" + demand);
    }

    private static void standbyAndCapture() {
        StreamPolicy policy = new StreamPolicy(true);
        expect(policy, false, false, UNKNOWN, "legacy receiver cannot start smart capture");
        ignored(policy, policy.plan().epoch, ACTIVE);
        policy.enableMonitor();
        int epoch = policy.plan().epoch;
        expect(policy, true, false, UNKNOWN, "waiting for the first PC report");
        policy.demand(epoch, IDLE);
        expect(policy, true, false, IDLE, "standby");
        policy.demand(epoch, ACTIVE);
        expect(policy, true, true, ACTIVE, "recording requested");

        Plan live = policy.plan();
        ignored(policy, epoch, ACTIVE);
        ignored(policy, epoch, UNKNOWN);
        ignored(policy, epoch, UNSUPPORTED + 1);
        policy.enableMonitor();
        policy.setSmart(true);
        policy.mute(false);
        check(policy.plan() == live, "repeated controls must not restart audio");

        policy.demand(epoch, IDLE);
        expect(policy, true, false, IDLE, "last PC recorder closed");
        policy.demand(epoch, ACTIVE);
        policy.demand(epoch, UNSUPPORTED);
        expect(policy, true, false, UNSUPPORTED, "monitor failure stops capture");
        policy.demand(epoch, ACTIVE);
        expect(policy, true, true, ACTIVE, "monitor recovered");
    }

    private static void manualMute() {
        StreamPolicy policy = new StreamPolicy(true);
        policy.enableMonitor();
        int live = policy.plan().epoch;
        policy.demand(live, ACTIVE);
        policy.mute(true);
        int muted = policy.plan().epoch;
        expect(policy, false, false, UNKNOWN, "manual mute interrupts capture");
        ignored(policy, live, ACTIVE);
        ignored(policy, muted, ACTIVE);

        policy.mute(false);
        expect(policy, true, false, UNKNOWN, "unmute requires fresh PC demand");
        ignored(policy, live, ACTIVE);
        ignored(policy, muted, ACTIVE);
        policy.demand(policy.plan().epoch, ACTIVE);
        expect(policy, true, true, ACTIVE, "new activation after unmute");
        ignored(policy, live, IDLE);

        policy.demand(policy.plan().epoch, IDLE);
        policy.mute(true);
        policy.setSmart(false);
        expect(policy, false, false, UNKNOWN, "mode change preserves standby mute");
        policy.setSmart(true);
        ignored(policy, policy.plan().epoch, ACTIVE);
        expect(policy, false, false, UNKNOWN, "manual mute wins in both modes");
    }

    private static void switchModes() {
        StreamPolicy policy = new StreamPolicy(false);
        expect(policy, false, true, UNKNOWN, "continuous mode works with a legacy receiver");
        policy.mute(true);
        policy.enableMonitor();
        expect(policy, false, false, UNKNOWN, "capability announcement cannot unmute");
        policy.mute(false);
        expect(policy, false, true, UNKNOWN, "explicit continuous resume");
        ignored(policy, policy.plan().epoch, IDLE);

        policy.setSmart(true);
        int first = policy.plan().epoch;
        expect(policy, true, false, UNKNOWN, "switching to smart stops continuous capture");
        policy.demand(first, ACTIVE);
        Plan smart = policy.plan();
        policy.setSmart(false);
        check(policy.plan() != smart, "changing modes must invalidate pre-roll");
        expect(policy, false, true, UNKNOWN, "continuous mode ignores PC usage");
        policy.setSmart(true);
        ignored(policy, first, ACTIVE);
        expect(policy, true, false, UNKNOWN, "previous smart activation has expired");
    }

    private static void networkInterruption() {
        StreamPolicy policy = new StreamPolicy(true);
        policy.enableMonitor();
        int first = policy.plan().epoch;
        policy.demand(first, ACTIVE);
        policy.transportLost();
        expect(policy, true, false, UNKNOWN, "lost transport clears active demand");
        ignored(policy, first, ACTIVE);
        policy.demand(policy.plan().epoch, ACTIVE);
        expect(policy, true, true, ACTIVE, "new PC request after recovery");
        policy.mute(true);
        policy.transportLost();
        expect(policy, false, false, UNKNOWN, "reconnection must preserve mute");
        ignored(policy, policy.plan().epoch, ACTIVE);
        policy.setSmart(false);
        policy.transportLost();
        expect(policy, false, false, UNKNOWN, "continuous mode stays muted too");
        policy.mute(false);
        Plan before = policy.plan();
        policy.transportLost();
        check(before != policy.plan(), "continuous capture loop and buffers invalidated");
        expect(policy, false, true, UNKNOWN, "continuous mode remains selected");
    }

    private static void epochRollover() {
        StreamPolicy policy = new StreamPolicy(true);
        policy.enableMonitor();
        for (int i = 0; i < 130; i++) {
            int previous = policy.plan().epoch;
            policy.mute(true);
            policy.mute(false);
            int current = policy.plan().epoch;
            check(current == ((previous + 2) & 255), "epoch must fit the unsigned wire byte");
            ignored(policy, previous, ACTIVE);
            policy.demand(current, ACTIVE);
            expect(policy, true, true, ACTIVE, "activation across epoch rollover");
        }
    }

    public static void main(String[] args) {
        standbyAndCapture();
        manualMute();
        switchModes();
        networkInterruption();
        epochRollover();
        System.out.println("StreamPolicy tests passed");
    }
}
