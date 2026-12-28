using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;

internal sealed class Trust {
#if TEST_LINK
    static string file;
    public static void UseTestFile(string path){file=path;}
#else
    static readonly string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MicRelay","peer.dat");
#endif
    public byte[] Fingerprint,Secret;
    static byte[] Hash(byte[] cert){using(var h=SHA256.Create())return h.ComputeHash(cert);}
    public static string Name(byte[] cert){return Prefix(Hash(cert));}
    static string Prefix(byte[] fp){return "MicRelay-"+BitConverter.ToString(fp,0,8).Replace("-","").ToLowerInvariant();}
    public string Instance {get{return Prefix(Fingerprint);}}
    public bool Matches(byte[] leaf){return Hash(leaf).SequenceEqual(Fingerprint);}
    public static Trust Load(){
        try{
            var value=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            try{
                if(value.Length==64)return new Trust{Fingerprint=value.Take(32).ToArray(),Secret=value.Skip(32).ToArray()};
            }finally{Array.Clear(value,0,value.Length);}
        }catch(Exception){}
        return null;
    }
    public static bool Save(byte[] leaf,byte[] secret){
        byte[] value=Hash(leaf).Concat(secret).ToArray();
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file,ProtectedData.Protect(value,null,DataProtectionScope.CurrentUser));
            return true;
        }catch(Exception){return false;}
        finally{Array.Clear(value,0,value.Length);}
    }
    public static void Forget(){if(File.Exists(file))File.Delete(file);}
}

// Legacy unicast mDNS queries from an ephemeral port. The phone answers on
// the same Wi-Fi interface it listens on. Discovery never authorizes a peer.
internal static class Discovery {
    const string service="_micrelay._tcp.local";
    static byte[] Query(){
        var query=new List<byte>{0x4d,0x52,0,0,0,1,0,0,0,0,0,0};
        foreach(string label in service.Split('.')){
            query.Add((byte)label.Length);
            query.AddRange(Encoding.ASCII.GetBytes(label));
        }
        query.AddRange(new byte[]{0,0,12,0,1});
        return query.ToArray();
    }
    static int Word(byte[] b,int pos){return (b[pos]<<8)|b[pos+1];}
    static string ReadName(byte[] data,ref int offset){
        int p=offset,tail=-1;
        var name=new StringBuilder();
        for(int steps=0;steps<32;steps++){
            int len=data[p++];
            if(len==0){offset=tail<0?p:tail;return name.ToString();}
            if((len&192)==192){
                if(tail<0)tail=p+1;
                p=((len&63)<<8)|data[p];continue;
            }
            if(len>63 || name.Length+len>255)break;
            if(name.Length>0)name.Append('.');
            name.Append(Encoding.UTF8.GetString(data,p,len));p+=len;
        }
        throw new InvalidDataException();
    }
    internal static bool Match(byte[] data,string wanted){
        try{
            if(data.Length<12 || (data[2]&128)==0)return false;
            int at=12;
            for(int i=0;i<Word(data,4);i++){ReadName(data,ref at);at+=4;}
            for(int i=0;i<Word(data,6);i++){
                string key=ReadName(data,ref at);
                int type=Word(data,at),size=Word(data,at+8);
                at+=10;
                if(at+size>data.Length)return false;
                if(type==12 && string.Equals(key,service,StringComparison.OrdinalIgnoreCase)){
                    int cursor=at;string target=ReadName(data,ref cursor);
                    string prefix=wanted??"MicRelay-";
                    if(cursor==at+size && target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)
                        && target.EndsWith("."+service,StringComparison.OrdinalIgnoreCase))return true;
                }
                at+=size;
            }
        }catch(IndexOutOfRangeException){}catch(ArgumentException){}catch(InvalidDataException){}
        return false;
    }
    public static IPAddress Find(string wanted,int ms){
        var sockets=new List<Socket>();
        try{
            byte[] question=Query();
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                if(nic.OperationalStatus!=OperationalStatus.Up || !nic.SupportsMulticast)continue;
                foreach(var item in nic.GetIPProperties().UnicastAddresses){
                    if(item.Address.AddressFamily!=AddressFamily.InterNetwork || !Link.Private(item.Address.ToString()))continue;
                    try{
                        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                        sockets.Add(socket);
                        socket.Bind(new IPEndPoint(item.Address,0));
                        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,item.Address.GetAddressBytes());
                        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
                        socket.SendTo(question,new IPEndPoint(IPAddress.Parse("224.0.0.251"),5353));
                    }catch(SocketException){}
                }
            }
            var time=Stopwatch.StartNew();
            while(sockets.Count>0 && time.ElapsedMilliseconds<ms){
                var readable=new List<Socket>(sockets);
                Socket.Select(readable,null,null,100000);
                foreach(Socket s in readable){
                    byte[] data=new byte[4096];EndPoint endpoint=new IPEndPoint(IPAddress.Any,0);
                    int length=s.ReceiveFrom(data,ref endpoint);
                    var from=(IPEndPoint)endpoint;
                    if(from.Port!=5353 || !Link.Private(from.Address.ToString()))continue;
                    Array.Resize(ref data,length);
                    if(Match(data,wanted))return from.Address;
                }
            }
        }catch(SocketException){}catch(NetworkInformationException){}
        finally{foreach(Socket s in sockets)s.Close();}
        return null;
    }
}
