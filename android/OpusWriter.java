package local.mic.relay;

import java.io.IOException;
import java.io.OutputStream;
import java.util.Arrays;

/** Encodes only the frames admitted by QuietGate. Never owns the TLS stream. */
final class OpusWriter extends OutputStream {
    private static native long create();
    private static native int encode(long handle,byte[] pcm,byte[] packet);
    private static native void destroy(long handle);

    private final OutputStream target;
    private final byte[] packet=new byte[3+1275];
    private long encoder;
    private boolean first=true;

    OpusWriter(OutputStream target){
        this.target=target;
        try{
            System.loadLibrary("micopus");
            encoder=create();
        }catch(UnsatisfiedLinkError unavailable){
            // A build without the optional native library sends 10 ms PCM.
        }
    }

    @Override public void write(int marker) throws IOException { target.write(marker); }

    @Override public void write(byte[] frame) throws IOException {
        if(encoder!=0){
            int size=encode(encoder,frame,packet);
            if(size>0 && size<=packet.length-3){
                packet[0]=(byte)(first?13:12); // reset the decoder on a new input
                packet[1]=(byte)(size>>8);
                packet[2]=(byte)size;
                target.write(packet,0,3+size);
                first=false;
                return;
            }
            close();
        }
        target.write(frame);
    }

    @Override public void close(){
        if(encoder!=0)destroy(encoder);
        encoder=0;
        Arrays.fill(packet,(byte)0);
    }
}
