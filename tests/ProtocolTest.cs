using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Linq;

// Does not send discovery packets or open any device. Exercise the production
// DNS parser and DPAPI store linked with a private temporary test filename.
internal static class ProtocolTest {
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    static void Main(){
        var cert=Encoding.ASCII.GetBytes("fixture-certificate");
        string instance=Trust.Name(cert);
        var message=new List<byte>{0,0,132,0,0,1,0,1,0,0,0,0};
        foreach(string label in "_micrelay._tcp.local".Split('.')){
            message.Add((byte)label.Length);
            message.AddRange(Encoding.ASCII.GetBytes(label));
        }
        message.AddRange(new byte[]{0,0,12,0,1,192,12,0,12,0,1,0,0,0,120,0,
            (byte)(instance.Length+3),(byte)instance.Length});
        message.AddRange(Encoding.ASCII.GetBytes(instance));
        message.AddRange(new byte[]{192,12});
        byte[] body=message.ToArray();
        Check(Discovery.Match(body,instance),"DNS-SD response");
        Check(Discovery.Match(body,null),"first discovery");
        Check(!Discovery.Match(body,"MicRelay-0000000000000000"),"wrong phone");
        for(int i=0;i<body.Length;i++)
            Check(!Discovery.Match(body.Take(i).ToArray(),null),"truncated response");
        body[12]=192;body[13]=12;
        Check(!Discovery.Match(body,null),"cycle");
        var name=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".dat");
        Trust.UseTestFile(name);
        try {
            byte[] token=Enumerable.Range(0,32).Select(i=>(byte)i).ToArray();
            Check(Trust.Save(cert,token),"save");
            var saved=Trust.Load();
            Check(saved!=null && saved.Instance==instance && saved.Matches(cert),"certificate");
            Check(!saved.Matches(new byte[]{1}),"refuse a different certificate");
            Check(saved.Secret.SequenceEqual(token),"trusted resume");
            Trust.Forget();
            Check(Trust.Load()==null,"forget");
        }finally{Trust.Forget();}
        Console.WriteLine("PASS: compressed mDNS, unrelated phone, truncated data, DPAPI trust and forget");
    }
}
