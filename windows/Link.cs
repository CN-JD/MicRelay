using System;
using System.Threading;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;

// Read audio on the transport thread. Keep Core Audio on one MTA thread so that
// the PC can request capture immediately even if the phone is between heartbeats.
internal sealed class CaptureControl : IDisposable {
    readonly Stream stream;
    readonly object sync=new object();
    readonly Timer idle;
    readonly int idlePeriod;
    Thread worker;
    int request=-1;
    bool closed;
    public CaptureControl(Stream output,bool resumable,bool modern){
        stream=output;
        idlePeriod=modern?45000:resumable?20000:3000;
        // With no phone wake lock, a scheduled send on the phone may sleep.
        // Let incoming TCP data prompt a reply instead.
        idle=new Timer(o=>{
            lock(sync){
                if(closed)return;
                try{stream.WriteByte(75);}
                catch(IOException){stream.Close();}
                catch(ObjectDisposedException){}
            }
        },null,Timeout.Infinite,Timeout.Infinite);
    }
    public void SetIdle(bool enabled){
        int period=enabled?idlePeriod:Timeout.Infinite;
        idle.Change(period,period);
    }
    public void MediaStatus(int id,bool enable){
        lock(sync){
            if(closed)return;
            stream.Write(new byte[]{(byte)(enable?'U':'B'),(byte)(id>>24),(byte)(id>>16),(byte)(id>>8),(byte)id},0,5);
        }
    }
    public void Abort(){try{stream.Close();}catch(IOException){}}
    public void Heartbeat(){lock(sync)stream.WriteByte(75);}
    public void EndSession(){
        if(!Monitor.TryEnter(sync,250))return;
        try{
            if(closed)return;
            closed=true;
            Monitor.PulseAll(sync);
            stream.WriteByte((byte)'X');
        }
        catch(IOException){}
        catch(ObjectDisposedException){}
        finally{Monitor.Exit(sync);}
    }
    public void Watch(int epoch){
        lock(sync){
            request=epoch;
            if(worker==null && epoch>=0){
                worker=new Thread(Run){IsBackground=true,Name="MicRelay capture demand"};
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
            Monitor.PulseAll(sync);
        }
    }
    void Run(){
        try{
            for(;;){
                int epoch;
                lock(sync){
                    while(!closed && request<0)Monitor.Wait(sync);
                    if(closed)return;
                    epoch=request;
                }
                using(var capture=new CaptureMonitor()){
                    int last=-1;
                    for(;;){
                        int status=capture.Poll();
                        if(status<0)status=2;
                        lock(sync){
                            if(closed || epoch!=request)break;
                            if(status!=last){
                                stream.Write(new byte[]{(byte)'D',(byte)epoch,(byte)status},0,3);
                                last=status;
                            }
                        }
                        capture.WaitForChange();
                        lock(sync){if(closed || epoch!=request)break;}
                    }
                }
            }
        }catch(Exception){
            // Never keep an active request alive after the monitoring thread dies.
            try{stream.Close();}catch(IOException){}
        }
    }
    public void Dispose(){
        lock(sync){closed=true;Monitor.PulseAll(sync);}
        idle.Dispose();
        if(worker!=null)worker.Join(1000);
    }
}

public enum AudioProfile { Fast, Opus, Classic }

public sealed class Link {
    public volatile bool Confirmed,Closed;
    public volatile int Gain=100,Level,Frames;
    public volatile int BufferMs,Trimmed,Underruns;
    public volatile AudioProfile Format=AudioProfile.Classic;
    public AudioProfile Preference;
    public long AudioBytes;
    public volatile bool Udp;
    internal int LocalPort;
    public volatile int Concealed,NetworkTrimmed;
    public bool Remember,Auto;
    public volatile bool TrustSaveFailed;
    public volatile bool EventRender;
    bool fast,opus,modern;
    public IPAddress Address;
    public Action<string,string> Show;
    readonly object lifetime=new object();
    readonly Stopwatch interrupted=new Stopwatch();
    TcpClient tcp;
    CaptureControl active;
    byte[] ticket,approvedLeaf;
    public void Cancel(){
        TcpClient current;
        CaptureControl control;
        lock(lifetime){
            if(Closed)return;
            Closed=true;
            Monitor.PulseAll(lifetime);
            current=tcp;
            control=active;
        }
        if(current==null)return;
        if(control==null){current.Close();return;}
        // Keep network writes off WPF's thread, including during window close.
        new Thread(()=>{
            try{current.SendTimeout=500;control.EndSession();}
            catch(SocketException){}
            catch(ObjectDisposedException){}
            finally{current.Close();}
        }).Start();
    }
    static void Read(Stream s,byte[] buf){Read(s,buf,buf.Length);}
    static void Read(Stream s,byte[] buf,int size){
        int pos=0;
        while(pos<size){
            int n=s.Read(buf,pos,size-pos);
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
        int delay=500;
        try{
            while(!Closed){
                try{
                    Connect();
                    break; // clean end or explicit cancellation
                }catch(SocketException){
                    if(ticket==null){why="未连上手机。检查手机地址、Wi-Fi 和路由器的设备隔离设置。";break;}
                }catch(IOException e){
                    if(ticket==null){if(e.Message.StartsWith("配对"))why=e.Message;break;}
                }catch(ObjectDisposedException){
                    if(ticket==null)break;
                }
                Level=BufferMs=0;
                if(Closed)break;
                if(!interrupted.IsRunning){
                    interrupted.Start();
                    delay=500;
                    Show("retry","");
                }
                if(delay>=4000 && Remember && approvedLeaf!=null){
                    var found=Discovery.Find(Trust.Name(approvedLeaf),950);
                    if(found!=null)Address=found;
                }
                if(interrupted.Elapsed.TotalMinutes>=30){why="自动重连已超时，请在两端重新配对。";break;}
                lock(lifetime){if(!Closed)Monitor.Wait(lifetime,delay);}
                delay=Math.Min(5000,delay*2);
            }
        }catch(AuthenticationException){why="无法验证原手机，请核对地址并重新配对。";}
        catch(InvalidDataException e){why=e.Message;}
        catch(InvalidOperationException e){why=e.Message;}
        catch(Exception){why="连接已结束，请在手机端重新连接。";}
        finally{
            if(ticket!=null)Array.Clear(ticket,0,ticket.Length);
            if(!Closed)Show("end",why);
        }
    }

    void Connect(){
        using(var client=new TcpClient(AddressFamily.InterNetwork)){
            lock(lifetime){
                if(Closed)return;
                tcp=client;
            }
            try{
                IAsyncResult connect=client.BeginConnect(Address,42861,null,null);
                using(var wait=connect.AsyncWaitHandle){
                    if(!wait.WaitOne(6000))throw new SocketException(10060);
                }
                client.EndConnect(connect);
                client.NoDelay=true;client.ReceiveTimeout=7500;client.SendTimeout=5000;
                // Only the initial, manually checked connection accepts a new
                // certificate. Never disclose a ticket based on the IP or CN.
                using(var ssl=new SslStream(client.GetStream(),false,
                    (sender,cert,chain,errors)=>cert!=null && cert.Subject=="CN=MicRelay" &&
                        (ticket==null || approvedLeaf.SequenceEqual(cert.GetRawCertData())))){
                    ssl.AuthenticateAsClient("MicRelay",null,SslProtocols.Tls12,false);
                    if(Closed)return;
                    bool retry=ticket!=null;
                    using(var cable=new Cable())
                    using(var media=new Media(this,cable,((IPEndPoint)client.Client.LocalEndPoint).Address)){
                        LocalPort=media.Port;
                        EventRender=cable.EventDriven;
                        if(!retry && !Pair(ssl,cable.SupportsFast,media.Port))return;
                        if(retry && fast && !cable.SupportsFast)
                            throw new InvalidOperationException("无法恢复低延迟播放，请检查 VB-CABLE 后重连。");
                        if(retry){
                            if(interrupted.Elapsed.TotalMinutes>=30)return;
                            ssl.Write(new byte[]{82,77,82,50}); // RMR2
                            ssl.Write(ticket);
                            int response=ssl.ReadByte();
                            if(response==10)return;
                            if(response!=9)throw new IOException();
                            Accept(ssl,media.Port);
                            interrupted.Reset();
                        }
                        using(var control=new CaptureControl(ssl,ticket!=null,modern)){
                            lock(lifetime){
                                if(Closed){if(ticket!=null)control.EndSession();return;}
                                if(ticket!=null)active=control;
                            }
                            try{
                                using(var decoder=new OpusDecoder())Receive(client,ssl,cable,control,decoder,media);
                            }
                            catch(InvalidDataException){if(ticket!=null)control.EndSession();throw;}
                            catch(ObjectDisposedException){throw;}
                            catch(InvalidOperationException){if(ticket!=null)control.EndSession();throw;}
                            finally{
                                media.Stop(false);
                                if(Closed && ticket!=null)control.EndSession();
                                lock(lifetime){active=null;}
                            }
                        }
                    }
                }
            }finally{lock(lifetime){tcp=null;}}
        }
    }

    void Accept(SslStream ssl,int port){
        if(modern && fast)ssl.Write(new byte[]{65,(byte)(port>>8),(byte)port});
        else ssl.WriteByte((byte)'A');
    }
    bool Pair(SslStream ssl,bool supportsFast,int port){
        byte[] leaf=ssl.RemoteCertificate.GetRawCertData();
        var saved=Remember?Trust.Load():null;
        if(saved!=null && saved.Matches(leaf)){
            ssl.Write(new byte[]{82,77,84,55}); // RMT7
            ssl.Write(saved.Secret);
            Array.Clear(saved.Secret,0,saved.Secret.Length);
            int response=ssl.ReadByte();
            if(response==9){
                modern=true;fast=supportsFast;Confirmed=true;
                Format=fast?AudioProfile.Fast:AudioProfile.Classic;
                ssl.WriteByte((byte)(fast?'U':'C'));
                return Ticket(ssl,leaf,port,true);
            }
            if(response!=10)throw new IOException();
        }
        if(Auto)throw new InvalidOperationException("请手动连接并核对新配对码。");
        byte[] client=new byte[16],phone=new byte[16];
        using(var rand=RandomNumberGenerator.Create())rand.GetBytes(client);
        // Older phones hash the full nonce and never request monitoring.
        client[0]=(byte)'M';client[1]=(byte)'R';client[2]=(byte)'S';client[3]=(byte)'1';
        client[4]=(byte)'F';client[5]=(byte)'1';client[6]=(byte)'0';
        if(Preference==AudioProfile.Fast){
            client[7]=(byte)'U';client[8]=(byte)'1';client[9]=(byte)'7';
        }
        ssl.Write(new byte[]{82,77,48,49});ssl.Write(client);Read(ssl,phone);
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
        if(Closed)return false;
        if(!Confirmed)throw new IOException("配对超时，请在两端重新连接。");
        bool resumable=phone[0]=='M' && phone[1]=='R' && phone[2]=='A' && (phone[3]=='2' || phone[3]=='3');
        fast=supportsFast && resumable && phone[3]=='3' && Preference!=AudioProfile.Classic;
        opus=fast && Preference==AudioProfile.Opus && OpusDecoder.Prepare();
        Format=opus?AudioProfile.Opus:fast?AudioProfile.Fast:AudioProfile.Classic;
        modern=resumable && phone[3]=='3' && phone[4]=='U' && phone[5]=='1' && phone[6]=='7' && Preference==AudioProfile.Fast;
        if(modern)ssl.WriteByte((byte)(fast?'U':'C'));
        else ssl.WriteByte((byte)(opus?'O':fast?'F':resumable?'R':'Y'));
        if(!resumable)return true;
        Show("wait","");
        return Ticket(ssl,leaf,port,false);
    }
    bool Ticket(SslStream ssl,byte[] leaf,int port,bool trusted){
        int response;
        do{response=ssl.ReadByte();}while(response==0 && !Closed);
        if(response!=8 || Closed)return false;
        byte[] key=new byte[32];
        Read(ssl,key);
        if(modern && !trusted){
            var credential=new byte[32];
            Read(ssl,credential);
            if(Remember)TrustSaveFailed=!Trust.Save(leaf,credential);
            Array.Clear(credential,0,credential.Length);
        }
        Accept(ssl,port);
        approvedLeaf=leaf;
        ticket=key;
        return true;
    }

    static int Number(Stream stream){
        byte[] data=new byte[4];Read(stream,data);
        return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,0));
    }
    void Receive(TcpClient client,SslStream ssl,Cable cable,CaptureControl control,OpusDecoder decoder,Media media){
        int last=-1;
        bool smart=false,idle=false;
        var heartbeat=Stopwatch.StartNew();
        byte[] frame=new byte[fast?320:640],header=new byte[2];
        byte[] packet=opus?new byte[1275]:null;
        while(!Closed){
            Read(ssl,header,1);
            int kind=header[0];
            if(kind==10 && ticket!=null)return;
            bool mixed=false;
            if(modern && fast && kind>=14 && kind<=18){
                if(kind==14){
                    int id=Number(ssl);
                    Read(ssl,header);
                    byte[] secret=new byte[32];Read(ssl,secret);
                    try{media.Start(control,id,header[0]*256+header[1],secret);}
                    finally{Array.Clear(secret,0,secret.Length);}
                    continue;
                }
                if(kind==18){media.Stop(true);continue;}
                if(kind==17){media.Quiet(Number(ssl));kind=4;mixed=true;}
                else{
                    if(kind==15){
                        int sequence=Number(ssl);
                        Read(ssl,frame);
                        media.Mirror(sequence,frame);
                    }
                    kind=1;mixed=true;
                }
            }else if(kind==1 || kind==11 || kind==12 || kind==13){
                if(kind==1 && !fast || kind==11 && fast){
                    Read(ssl,frame);
                    Format=fast?AudioProfile.Fast:AudioProfile.Classic;
                    Interlocked.Add(ref AudioBytes,frame.Length+1);
                }else if(opus && (kind==12 || kind==13)){
                    Read(ssl,header);
                    int size=header[0]*256+header[1];
                    if(size<1 || size>packet.Length)throw new InvalidDataException("无效的 Opus 音频长度。");
                    Read(ssl,packet,size);
                    decoder.Decode(packet,size,frame,kind==13);
                    Format=AudioProfile.Opus;
                    Interlocked.Add(ref AudioBytes,size+3);
                }else throw new InvalidDataException("音频格式与连接协商结果不符。");
                kind=1;
            }
            bool resting=kind==2 || kind==3 || kind==7;
            if(resting || kind==5 || kind==6)media.Stop(false);
            if(resting!=idle){
                idle=resting;
                control.SetIdle(idle);
                client.ReceiveTimeout=idle?(ticket!=null?135000:15000):7500;
                control.Heartbeat();heartbeat.Restart();
            }else if(!idle && heartbeat.ElapsedMilliseconds>=800){
                control.Heartbeat();heartbeat.Restart();
            }
            if(kind==5 || kind==6){
                smart=kind==5;
                int epoch=smart?ssl.ReadByte():-1;
                if(smart && epoch<0)throw new EndOfStreamException();
                control.Watch(epoch);
                cable.Flush();decoder.Dispose();Level=BufferMs=0;last=-1;
                continue;
            }
            if(kind!=last){
                if(kind==0)Show("wait","");
                else if(resting && (kind==2 || smart)){
                    cable.Flush();decoder.Dispose();Level=BufferMs=0;
                    Show(kind==2?"mute":kind==3?"standby":"unsupported","");
                }
                else if(kind==4 && smart){if(!mixed)cable.Quiet();Level=0;Show("quiet","");}
                else if(kind==1)Show("live",smart?"smart":"");
                else throw new InvalidDataException("收到不支持的音频格式。");
                last=kind;
            }
            if(kind!=1 || mixed)continue;
            Play(frame,0,cable,0);
        }
    }
    internal void Play(byte[] frame,int bytes,Cable cable,int networkMs){
        if(bytes>0)Interlocked.Add(ref AudioBytes,bytes);
        int peak=0,gain=Gain;
        for(int i=0;i<frame.Length;i+=2){
            int v=(short)(frame[i]|frame[i+1]<<8);
            if(gain!=100){
                v=Math.Max(-32768,Math.Min(32767,v*gain/100));
                frame[i]=(byte)v;frame[i+1]=(byte)(v>>8);
            }
            peak=Math.Max(peak,Math.Abs(v));
        }
        Level=Math.Max(peak,Level*(fast?89:80)/100);
        if(Closed)return;
        cable.Write(frame);
        BufferMs=cable.BufferMs+networkMs;Trimmed=cable.Trimmed+NetworkTrimmed;Underruns=cable.Underruns;
        Frames++;
    }
}
