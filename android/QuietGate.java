package local.mic.relay;

import java.io.IOException;
import java.io.OutputStream;
import java.util.Arrays;

/** Low-level audio gate. Durations stay constant across capture frame sizes. */
final class QuietGate {
    interface TimedOutput { void offset(int framesAgo); }
    private static final int QUIET_PACKET = 4;

    private final byte[][] pending;
    private final int quietLimit, markerInterval;
    private int next, count, quietFrames;

    QuietGate(){this(20);}
    QuietGate(int frameMs){
        if(frameMs!=10 && frameMs!=20)throw new IllegalArgumentException();
        quietLimit=frameMs==10?30:20;
        markerInterval=frameMs==10?80:20;
        // Preserve soft syllables before the peak that opens the gate.
        pending=new byte[frameMs==10?5:4][1+32*frameMs];
    }

    // Suppress only low background noise (RMS below ~-51 dBFS). A short
    // consonant can have little total energy, so a single peak also opens it.
    private static boolean audible(byte[] frame) {
        long energy = 0;
        for (int i = 1; i < frame.length; i += 2) {
            int sample = (frame[i] & 255) | (frame[i + 1] << 8);
            if (Math.abs(sample) >= 512) return true;
            energy += sample * sample;
        }
        return energy >= 96L * 96 * ((frame.length-1)/2);
    }

    void write(byte[] frame, OutputStream out) throws IOException {
        if (audible(frame)) {
            // Only replay frames that were withheld, oldest first.
            while (count > 0) {
                if(out instanceof TimedOutput)((TimedOutput)out).offset(count);
                out.write(pending[(next + pending.length - count) % pending.length]);
                count--;
            }
            quietFrames = 0;
            out.write(frame);
            return;
        }

        quietFrames++;
        if (count == 0 && quietFrames < quietLimit) {
            out.write(frame);
            return;
        }
        if (count == 0 || quietFrames >= markerInterval) {
            out.write(QUIET_PACKET);
            quietFrames = 0;
        }
        // The caller reuses its input buffer on every read.
        System.arraycopy(frame, 0, pending[next], 0, frame.length);
        next = (next + 1) % pending.length;
        if (count < pending.length) count++;
    }

    void reset() {
        for (byte[] frame : pending) Arrays.fill(frame, (byte) 0);
        next = count = quietFrames = 0;
    }
}
