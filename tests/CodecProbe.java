package local.mic.relay;

import android.app.Activity;
import android.app.Instrumentation;
import android.os.Bundle;
import android.util.Base64;
import java.io.ByteArrayOutputStream;

// Generate a 500 ms test sweep. The test APK has no microphone permission.
public final class CodecProbe extends Instrumentation {
    @Override public void onCreate(Bundle args) {
        super.onCreate(args);
        start();
    }
    @Override public void onStart() {
        Bundle result=new Bundle();
        try{
            ByteArrayOutputStream packets=new ByteArrayOutputStream();
            byte[] frame=new byte[321];
            frame[0]=11;
            try(OpusWriter writer=new OpusWriter(packets)){
                for(int f=0;f<50;f++){
                    for(int i=0;i<160;i++){
                        double t=(f*160+i)/16000.0;
                        int sample=(int)(11000*Math.sin(2*Math.PI*(250*t+2500*t*t)));
                        frame[1+2*i]=(byte)sample;
                        frame[2+2*i]=(byte)(sample>>8);
                    }
                    writer.write(frame);
                }
            }
            if(packets.size()!=50*53)throw new AssertionError("Opus fallback or unexpected packet size");
            result.putString("packets",Base64.encodeToString(packets.toByteArray(),Base64.NO_WRAP));
            finish(Activity.RESULT_OK,result);
        }catch(Throwable failure){
            result.putString("error",failure.toString());
            finish(Activity.RESULT_CANCELED,result);
        }
    }
}
