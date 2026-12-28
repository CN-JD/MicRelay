package local.mic.relay;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.Arrays;

/** Standalone JVM tests with synthetic PCM. No Android runtime or microphone. */
public final class QuietGateTest {
    private final QuietGate gate = new QuietGate();
    private final byte[] input = new byte[641];
    private final ByteArrayOutputStream output = new ByteArrayOutputStream();
    private final ByteArrayOutputStream expected = new ByteArrayOutputStream();

    private void send(int level, boolean expectPcm) throws IOException {
        input[0] = 1;
        for (int i = 1; i < input.length; i += 2) {
            int sample = (i & 2) == 0 ? level : -level;
            input[i] = (byte) sample;
            input[i + 1] = (byte) (sample >> 8);
        }
        if (expectPcm) expected.write(input);
        gate.write(input, output);
    }

    private void check(String message) {
        if (!Arrays.equals(output.toByteArray(), expected.toByteArray()))
            throw new AssertionError(message + ": " + output.size() + " bytes, expected " + expected.size());
    }

    private void briefPause() throws IOException {
        for (int i = 0; i < 19; i++) send(0, true);
    }

    private void quietCadence() throws IOException {
        // A 60 s quiet interval emits 19 PCM frames and 150 one-byte markers.
        briefPause();
        check("short gap stays live");
        for (int i = 0; i < 150; i++) {
            if (i != 0) {
                for (int j = 0; j < 19; j++) send(0, false);
                check("no PCM between quiet markers");
            }
            send(45, false);
            expected.write(4);
            check("quiet marker " + i);
        }
    }

    private void speechAndRecovery() throws IOException {
        for (int i = 0; i < 50; i++) send(128, true);
        briefPause();
        send(128, true);
        briefPause();
        send(17, false);
        expected.write(4);
        check("400 ms gate resets on speech");
        expected.write(input);
        send(128, true);
        check("one withheld frame, no duplication of live audio");

        briefPause();
        for (int i = 0; i < 26; i++) {
            send(i + 1, false);
            if (i == 0 || i == 20) expected.write(4);
            if (i >= 22) expected.write(input);
        }
        // A short, negative transient at the last sample should open the gate
        // even though its frame RMS is below threshold.
        Arrays.fill(input, 1, input.length, (byte) 0);
        input[640] = -3;
        expected.write(input);
        gate.write(input, output);
        send(0, true);
        check("last four frames in order before onset, even after ring wrap");
    }

    private void resetWhileQuiet() throws IOException {
        briefPause();
        for (int i = 0; i < 8; i++) send(8, false);
        expected.write(4);
        gate.reset();
        briefPause();
        send(32767, true);
        check("no audio or timing carried across mute or reconnect");
    }

    private void shortFrames() throws IOException {
        QuietGate fast = new QuietGate(10);
        byte[] packet = new byte[321];
        packet[0] = 11;
        for (int i = 0; i < 29; i++) {
            fast.write(packet, output);
            expected.write(packet);
        }
        check("290 ms short silence");
        for (int i = 0; i < 86; i++) {
            packet[1] = (byte)i;
            fast.write(packet, output);
            if (i == 0 || i == 80) expected.write(4);
            if (i >= 81) expected.write(packet);
        }
        packet[320] = 3;
        expected.write(packet);
        fast.write(packet, output);
        check("10 ms onset retains last 50 ms in order");
        // At 96 RMS the shorter frame must be sent, including after a flush.
        fast.reset();
        for(int i=1;i<321;i+=2){packet[i]=96;packet[i+1]=0;}
        for(int i=0;i<50;i++){
            expected.write(packet);fast.write(packet,output);
        }
        check("RMS threshold independent of frame duration");
    }

    public static void main(String[] args) throws IOException {
        new QuietGateTest().quietCadence();
        new QuietGateTest().speechAndRecovery();
        new QuietGateTest().resetWhileQuiet();
        new QuietGateTest().shortFrames();
        System.out.println("QuietGate tests passed");
    }
}
