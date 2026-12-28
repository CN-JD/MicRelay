using System;
using System.IO;

static class CodecProbe {
    static int Main(string[] args){
        if(!OpusDecoder.Prepare())return 1;
        byte[] data=File.ReadAllBytes(args[0]), packet=new byte[50], output=new byte[320];
        double[] signal=new double[8000], decoded=new double[8000];
        if(data.Length!=2650)return 2;
        using(var decoder=new OpusDecoder()){
            for(int f=0;f<50;f++){
                int start=53*f;
                if(data[start]!=(f==0?13:12) || data[start+1]!=0 || data[start+2]!=50)return 3;
                Buffer.BlockCopy(data,start+3,packet,0,50);
                decoder.Decode(packet,50,output,f==0);
                for(int i=0;i<160;i++){
                    int index=f*160+i;
                    double t=index/16000.0;
                    signal[index]=Math.Sin(2*Math.PI*(250*t+2500*t*t));
                    decoded[index]=BitConverter.ToInt16(output,i*2);
                }
            }
            try{decoder.Decode(packet,0,output,false);return 4;}catch(InvalidDataException){}
            decoder.Dispose();
            try{decoder.Decode(packet,50,output,false);return 5;}catch(InvalidDataException){}
        }
        double best=0;
        int delay=0;
        for(int k=0;k<480;k++){
            double xy=0,xx=0,yy=0;
            for(int i=0;i<signal.Length-k;i++){
                double x=signal[i],y=decoded[i+k];
                xy+=x*y;xx+=x*x;yy+=y*y;
            }
            double corr=xy/Math.Sqrt(xx*yy);
            if(corr>best){best=corr;delay=k;}
        }
        Console.WriteLine("Android Opus -> Windows: 50 packets, test sweep correlation {0:F3}, codec offset {1:F2} ms",best,delay/16.0);
        return best>0.85 && delay<240?0:6;
    }
}
