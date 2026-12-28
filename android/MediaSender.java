package local.mic.relay;

import java.io.*;
import java.net.*;
import java.security.*;
import java.util.Arrays;
import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/** A single capture generation. Never waits for a UDP response on the audio thread.
 * All negotiation, burst protection and fallback run inside the approved TLS session.
 */
final class MediaSender extends OutputStream implements QuietGate.TimedOutput {
    private final DataOutputStream tls;
    private final int generation;
    private DatagramSocket socket;
    private Cipher cipher;
    private SecretKeySpec key;
    private final byte[] packet=new byte[12+320+16], mirror=new byte[325];
    private final DatagramPacket datagram=new DatagramPacket(packet,packet.length);
    private final byte[][] recent=new byte[16][320];
    private int seq, ticks, protectedFrames=10, saved;
    private boolean deliveredUdp;
    private int offset;
    @Override public void offset(int framesAgo){offset=framesAgo*160;}
    private volatile boolean ready, failed;

    MediaSender(OutputStream output, InetAddress local, InetAddress peer, int port, int id) throws IOException {
        tls=new DataOutputStream(output);
        generation=id;
        if(port==0)return;
        byte[] secret=new byte[32];
        try{
            new SecureRandom().nextBytes(secret);
            key=new SecretKeySpec(secret,"AES");
            cipher=Cipher.getInstance("AES/GCM/NoPadding");
            socket=new DatagramSocket(new InetSocketAddress(local,0));
            InetSocketAddress destination=new InetSocketAddress(peer,port);
            datagram.setSocketAddress(destination);
        }catch(GeneralSecurityException | IOException | RuntimeException unavailable){
            close();
            Arrays.fill(secret,(byte)0);
            return;
        }
        try{
            tls.write(14);
            tls.writeInt(id);
            tls.writeShort(socket.getLocalPort());
            tls.write(secret);
        }catch(IOException error){close();throw error;}
        finally{Arrays.fill(secret,(byte)0);}
    }

    void control(int id,boolean allow){
        if(id==generation){
            if(allow)ready=true;
            else failed=true;
        }
    }
    // Advance the sample clock even if QuietGate withholds an interval.
    void tick(){ticks+=160;}
    private static void put(byte[] b,int pos,int n){
        b[pos]=(byte)(n>>>24);b[pos+1]=(byte)(n>>>16);
        b[pos+2]=(byte)(n>>>8);b[pos+3]=(byte)n;
    }
    private void reliable(int number,byte[] data,int pos) throws IOException {
        mirror[0]=15;
        put(mirror,1,number);
        System.arraycopy(data,pos,mirror,5,320);
        tls.write(mirror);
    }
    private void fallback() throws IOException {
        // A 160 ms history covers the receiver's stall deadline. Its reorder
        // queue ignores already consumed sequence numbers, including mirrors.
        socket.close();socket=null;
        if(deliveredUdp)for(int i=seq-saved;i<seq;i++)reliable(i,recent[i&15],0);
        tls.write(18);
        clearHistory();
    }
    @Override public void write(int marker) throws IOException {
        if(marker!=4 || socket==null){tls.write(marker);return;}
        if(failed){fallback();tls.write(marker);return;}
        tls.write(17);
        tls.writeInt(seq);
        protectedFrames=15; // 50 ms pre-roll plus 100 ms of speech
        deliveredUdp=false;
        clearHistory();
    }
    @Override public void write(byte[] frame) throws IOException {
        if(socket==null){tls.write(frame);return;}
        if(failed || (!ready && seq>=32) || seq==Integer.MAX_VALUE){
            fallback();
            tls.write(frame);
            return;
        }
        boolean confirmed=ready;
        boolean mirrored=!confirmed || protectedFrames>0;
        if(mirrored)reliable(seq,frame,1);
        if(protectedFrames>0)protectedFrames--;
        if(confirmed || seq%4==0){
            put(packet,0,generation);
            put(packet,4,seq);
            put(packet,8,ticks-offset);
            try{
                // Fresh key for every capture, monotonic sequence. No re-encryption on retry.
                cipher.init(Cipher.ENCRYPT_MODE,key,new GCMParameterSpec(128,packet,0,12));
                cipher.updateAAD(packet,0,12);
                int length=cipher.doFinal(frame,1,320,packet,12);
                if(length!=336)throw new GeneralSecurityException();
                socket.send(datagram);
                if(!mirrored)deliveredUdp=true;
            }catch(GeneralSecurityException | IOException | RuntimeException error){
                fallback();
                if(!mirrored)tls.write(frame);
                return;
            }
        }
        offset=0;
        System.arraycopy(frame,1,recent[seq&15],0,320);
        saved=Math.min(16,saved+1);
        if(++seq%100==0 && confirmed)tls.write(16);
    }
    private void clearHistory(){
        saved=0;
        for(byte[] block:recent)Arrays.fill(block,(byte)0);
    }
    @Override public void close(){
        if(socket!=null){socket.close();socket=null;}
        key=null;cipher=null;
        clearHistory();
        Arrays.fill(mirror,(byte)0);
    }
}
