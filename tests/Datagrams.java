import java.net.*;
import java.io.*;

// Emulator-only local relay. adb forward supports TCP only. The AVD reaches
// the host loopback at 10.0.2.2 and forwards ciphertext without a media key.
public final class Datagrams {
    public static void main(String[] args) throws Exception {
        int port=Integer.parseInt(args[1]);
        InetAddress host=InetAddress.getByName("10.0.2.2");
        InetAddress ip=InetAddress.getByName(args[0]);
        try(DatagramSocket rx=new DatagramSocket(port,ip);
            DatagramSocket tx=new DatagramSocket()){
            rx.setSoTimeout(20000);
            System.out.println("ready");
            byte[] buffer=new byte[512];
            DatagramPacket packet=new DatagramPacket(buffer,buffer.length);
            boolean cut=false;
            int total=0;
            for(;;){
                packet.setLength(buffer.length);
                rx.receive(packet);
                if(!packet.getAddress().equals(ip) || packet.getLength()!=348)continue;
                int seq=(buffer[4]&255)<<24|(buffer[5]&255)<<16|(buffer[6]&255)<<8|buffer[7]&255;
                if(seq==16)continue; // one missing packet in an otherwise complete stream
                if(seq==19)buffer[100]^=1; // must fail authentication before playback
                if(seq>=160)cut=true;
                if(!cut){
                    tx.send(new DatagramPacket(buffer,348,host,port));
                    if(seq%7==0)tx.send(new DatagramPacket(buffer,348,host,port));
                    total++;
                }else{
                    System.out.println("cut after "+total);
                    break;
                }
            }
        }
    }
}
