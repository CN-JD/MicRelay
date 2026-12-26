using System;
using System.Threading;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;

public sealed class Cable : IDisposable {
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public ushort tag,channels;
        public uint samplesPerSec,bytesPerSec;
        public ushort align,bits,extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr data;
        public uint length,recorded;
        public IntPtr user;
        public uint flags,loops;
        public IntPtr next,reserved;
    }
    const string lib="winmm.dll";
    [DllImport(lib)] static extern uint waveOutGetNumDevs();
    [DllImport(lib)] static extern int waveOutGetDevCapsW(IntPtr id, IntPtr result,int size);
    [DllImport(lib)] static extern int waveOutOpen(out IntPtr dev, int id,ref Format fmt,IntPtr cb,IntPtr user,int flags);
    [DllImport(lib)] static extern int waveOutPrepareHeader(IntPtr dev,IntPtr h,int size);
    [DllImport(lib)] static extern int waveOutUnprepareHeader(IntPtr dev,IntPtr h,int size);
    [DllImport(lib)] static extern int waveOutWrite(IntPtr dev,IntPtr h,int size);
    [DllImport(lib)] static extern int waveOutReset(IntPtr dev);
    [DllImport(lib)] static extern int waveOutClose(IntPtr dev);
    [DllImport(lib)] static extern int waveOutPause(IntPtr dev);
    [DllImport(lib)] static extern int waveOutRestart(IntPtr dev);
    [DllImport(lib)] static extern int waveOutGetID(IntPtr dev,out uint id);
    static bool IsCable(int id){
        IntPtr buf=Marshal.AllocHGlobal(84);
        try{
            if(waveOutGetDevCapsW((IntPtr)id,buf,84)!=0)return false;
            string s=Marshal.PtrToStringUni(IntPtr.Add(buf,8),32).TrimEnd('\0');
            return s.IndexOf("VB-Audio Virtual",StringComparison.OrdinalIgnoreCase)>=0 &&
                s.IndexOf("16 Ch",StringComparison.OrdinalIgnoreCase)<0;
        }finally{Marshal.FreeHGlobal(buf);}
    }
    public static int Find(){
        int n=(int)waveOutGetNumDevs();
        for(int i=0;i<n;i++)if(IsCable(i))return i;
        return -1;
    }
    const int Bytes=640;
    static readonly int Size=Marshal.SizeOf(typeof(Header));
    static readonly int Flags=(int)Marshal.OffsetOf(typeof(Header),"flags");
    IntPtr device;
    IntPtr[] blocks=new IntPtr[7];
    int index,priming;
    static void Check(int error){if(error!=0)throw new IOException("无法写入 VB-CABLE，请检查设备状态或重启电脑。");}
    public Cable(){
        int id=Find();if(id<0)throw new IOException("未找到 VB-CABLE，请先安装驱动并重启电脑。");
        Format fmt=new Format{tag=1,channels=1,samplesPerSec=16000,bytesPerSec=32000,align=2,bits=16};
        Check(waveOutOpen(out device,id,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
        try {
            uint actual;Check(waveOutGetID(device,out actual));
            if(!IsCable((int)actual))throw new IOException("音频设备已更换，请重新连接。");
            for(int i=0;i<blocks.Length;i++){
                IntPtr p=blocks[i]=Marshal.AllocHGlobal(Size+Bytes);
                Header h=new Header{data=IntPtr.Add(p,Size),length=Bytes};
                Marshal.StructureToPtr(h,p,false);
                Check(waveOutPrepareHeader(device,p,Size));
            }
            Flush();
        }catch{Dispose();throw;}
    }
    public void Flush(){
        Check(waveOutReset(device));Check(waveOutPause(device));priming=3;index=0;
    }
    public void Write(byte[] block){
        IntPtr p=blocks[index];
        if((Marshal.ReadInt32(p,Flags)&16)!=0)return;
        Marshal.Copy(block,0,IntPtr.Add(p,Size),Bytes);
        Check(waveOutWrite(device,p,Size));index=(index+1)%blocks.Length;
        if(priming>0 && --priming==0)Check(waveOutRestart(device));
    }
    public void Dispose(){
        if(device==IntPtr.Zero)return;
        waveOutReset(device);
        foreach(IntPtr ptr in blocks)if(ptr!=IntPtr.Zero){
            if(waveOutUnprepareHeader(device,ptr,Size)==0)Marshal.FreeHGlobal(ptr);
        }
        waveOutClose(device);device=IntPtr.Zero;
    }
}

public sealed class Link {
    public volatile bool Confirmed,Closed;
    public volatile int Gain=100,Level,Frames;
    public IPAddress Address;
    public Action<string,string> Show;
    readonly TcpClient tcp=new TcpClient(AddressFamily.InterNetwork);
    public void Cancel(){Closed=true;tcp.Close();}
    static void Read(Stream s,byte[] buf){
        int pos=0;
        while(pos<buf.Length){
            int n=s.Read(buf,pos,buf.Length-pos);
            if(n==0)throw new EndOfStreamException();
            pos+=n;
        }
    }
    public static bool Private(string ip){
        IPAddress a;
        if(ip.Split('.').Length!=4||!IPAddress.TryParse(ip,out a)||a.AddressFamily!=AddressFamily.InterNetwork||a.ToString()!=ip)return false;
        byte[] b=a.GetAddressBytes();
        return b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31;
    }
    public void Run(){
        string why="已断开，重新连接前请先在手机上点「重新连接」。";
        try{
            using(tcp){
                IAsyncResult connect=tcp.BeginConnect(Address,42861,null,null);
                if(!connect.AsyncWaitHandle.WaitOne(6000))throw new SocketException(10060);
                tcp.EndConnect(connect);tcp.NoDelay=true;tcp.ReceiveTimeout=7500;tcp.SendTimeout=5000;
                // Local self-signed leaf. Both users must verify the certificate-bound code
                // before either recording or forwarding audio. No system trust changes.
                using(SslStream ssl=new SslStream(tcp.GetStream(),false,
                    (sender,cert,chain,errors)=>cert!=null && cert.Subject=="CN=MicRelay")){
                    ssl.AuthenticateAsClient("MicRelay",null,SslProtocols.Tls12,false);
                    byte[] client=new byte[16],phone=new byte[16];
                    using(var rand=RandomNumberGenerator.Create())rand.GetBytes(client);
                    ssl.Write(new byte[]{82,77,48,49});ssl.Write(client);Read(ssl,phone);
                    byte[] leaf=ssl.RemoteCertificate.GetRawCertData();
                    string pin;
                    using(var sha=SHA256.Create()){
                        sha.TransformBlock(leaf,0,leaf.Length,leaf,0);
                        sha.TransformBlock(client,0,16,client,0);
                        sha.TransformFinalBlock(phone,0,16);
                        string hex=BitConverter.ToString(sha.Hash,0,6).Replace("-","");
                        pin=hex.Substring(0,4)+"  "+hex.Substring(4,4)+"  "+hex.Substring(8);
                    }
                    Show("pair",pin);
                    for(int i=0;!Closed&&!Confirmed&&i<1100;i++)Thread.Sleep(100);
                    if(Closed)return;
                    if(!Confirmed)throw new IOException("配对超时，请在两端重新连接。");
                    using(Cable cable=new Cable()){
                        ssl.WriteByte(89);int last=-1;
                        var heartbeat=System.Diagnostics.Stopwatch.StartNew();
                        byte[] frame=new byte[640];
                        while(!Closed){
                            int kind=ssl.ReadByte();
                            if(kind<0)break;
                            if(heartbeat.ElapsedMilliseconds>=800){ssl.WriteByte(75);heartbeat.Restart();}
                            if(kind!=last){
                                if(kind==0)Show("wait","");
                                else if(kind==2){cable.Flush();Level=0;Show("mute","");}
                                else if(kind==1)Show("live","");
                                else throw new IOException("收到不支持的音频格式。");
                                last=kind;
                            }
                            if(kind!=1)continue;
                            Read(ssl,frame);
                            int peak=0,gain=Gain;
                            for(int i=0;i<frame.Length;i+=2){
                                int v=(short)(frame[i]|frame[i+1]<<8);
                                v=Math.Max(-32768,Math.Min(32767,v*gain/100));
                                peak=Math.Max(peak,Math.Abs(v));frame[i]=(byte)v;frame[i+1]=(byte)(v>>8);
                            }
                            Level=Math.Max(peak,Level*8/10);
                            cable.Write(frame);Frames++;
                        }
                    }
                }
            }
        }catch(SocketException){why="未连上手机。检查手机地址、Wi-Fi 和路由器的设备隔离设置。";}
        catch(AuthenticationException){why="加密连接失败，请核对地址并重开手机端。";}
        catch(IOException e){if(e.Message.StartsWith("无法")||e.Message.StartsWith("未找到")||e.Message.StartsWith("配对"))why=e.Message;}
        catch(Exception){why="连接已结束，请在手机端重新连接。";}
        finally{if(!Closed)Show("end",why);}
    }
}
