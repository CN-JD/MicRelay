using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Shared-mode WASAPI rendering to CABLE Input only. GetCurrentPadding reports
// unread samples, whereas waveOut headers can stay busy after playback.
public sealed class Cable : IDisposable {
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public ushort tag,channels;
        public uint samplesPerSec,bytesPerSec;
        public ushort align,bits,extra;
    }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient {
        void Initialize(int mode,uint flags,long duration,long period,ref Format format,IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle();
        void GetService(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRender {
        void GetBuffer(uint frames,out IntPtr data);
        void ReleaseBuffer(uint frames,uint flags);
    }

    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly Playout timing=new Playout();
    readonly byte[][] recent=new byte[8][];
    readonly WaveCable fallback;
    readonly EventRender events;
    public bool EventDriven {get{return events!=null;}}
    IAudioClient client;
    IRender sink;
    int index;
    bool running;
    public bool SupportsFast {get{return fallback==null;}}
    public static int Find(){return WaveCable.Find();}
    public int BufferMs {get{return events!=null?events.TargetMs:fallback==null?timing.Target*timing.FrameMs:60;}}
    public int Trimmed {get{return events!=null?events.Trimmed:timing.Trimmed;}}
    public int Underruns {get{return events!=null?events.Underruns:timing.Underruns;}}

    public Cable(bool preferEvents=true){
        if(preferEvents){events=EventRender.Open();if(events!=null)return;}
        try{
            var endpoint=CaptureMonitor.FindCable(true);
            if(endpoint!=null){
                try{
                    Guid iid=typeof(IAudioClient).GUID;
                    object instance;
                    endpoint.Activate(ref iid,23,IntPtr.Zero,out instance);
                    client=(IAudioClient)instance;
                    var format=new Format{tag=1,channels=1,samplesPerSec=16000,bytesPerSec=32000,align=2,bits=16};
                    const uint autoConvertPcm=0x80000000;
                    client.Initialize(0,autoConvertPcm,1500000,0,ref format,IntPtr.Zero);
                    uint capacity;client.GetBufferSize(out capacity);
                    if(capacity>=2240){
                        iid=typeof(IRender).GUID;
                        client.GetService(ref iid,out instance);
                        sink=(IRender)instance;
                        for(int i=0;i<recent.Length;i++)recent[i]=new byte[640];
                        return;
                    }
                }finally{Marshal.ReleaseComObject(endpoint);}
            }
        }catch(COMException){ /* Fall back before profile negotiation. */ }
        ReleaseClient();
        fallback=new WaveCable();
    }

    void Stop(){
        if(running){client.Stop();running=false;}
    }
    void Start(){
        if(!running){client.Start();running=true;}
    }
    public void Flush(){
        if(events!=null){events.Flush();return;}
        if(fallback!=null){fallback.Flush();return;}
        try{
            Stop();client.Reset();
            timing.Reset();index=0;
            foreach(byte[] block in recent)Array.Clear(block,0,block.Length);
        }catch(COMException e){throw OutputError(e);}
    }
    public void Quiet(){
        if(events!=null){events.Quiet();return;}
        if(fallback!=null)return;
        try{
            uint padding;client.GetCurrentPadding(out padding);
            if(timing.Start((int)padding,true))Start();
            timing.Quiet();
        }catch(COMException e){throw OutputError(e);}
    }

    void Submit(byte[] data,int length){
        uint samples=(uint)(length/2);
        IntPtr output;
        sink.GetBuffer(samples,out output);
        try{Marshal.Copy(data,0,output,length);}
        finally{sink.ReleaseBuffer(samples,0);}
    }
    public void Write(byte[] block){
        if(fallback!=null){fallback.Write(block);return;}
        if(block.Length!=320 && block.Length!=640)throw new ArgumentException("Invalid PCM length");
        if(events!=null){events.Write(block);return;}
        try{
            int samples=block.Length/2;
            uint padding;client.GetCurrentPadding(out padding);
            int queued=((int)padding+samples-1)/samples;
            int drop=timing.Arrive(block.Length/32,clock.ElapsedMilliseconds,queued);
#if PLAYOUT_TRACE
            Console.Error.WriteLine("{0},{1},{2},{3},{4}",clock.ElapsedMilliseconds,padding,timing.Target,drop,timing.Underruns);
#endif
            if(drop>0){
                // Catch up after a burst by re-priming with the newest complete
                // blocks. The leading partial block is always among those dropped.
                Stop();client.Reset();
                queued-=drop;
                for(int i=queued;i>0;i--)Submit(recent[(index+recent.Length-i)%recent.Length],block.Length);
            }else if(!timing.Playing)Stop();
            Submit(block,block.Length);
            Buffer.BlockCopy(block,0,recent[index],0,block.Length);
            index=(index+1)%recent.Length;
            if(timing.Start(queued+1,false))Start();
        }catch(COMException e){throw OutputError(e);}
    }
    static InvalidOperationException OutputError(COMException e){
        return new InvalidOperationException("无法写入 VB-CABLE，请检查设备状态后重连。",e);
    }
    void ReleaseClient(){
        if(client!=null)try{Stop();}catch(COMException){}
        if(sink!=null){Marshal.ReleaseComObject(sink);sink=null;}
        if(client!=null){Marshal.ReleaseComObject(client);client=null;}
    }
    public void Dispose(){
        if(events!=null){events.Dispose();return;}
        if(fallback!=null)fallback.Dispose();
        ReleaseClient();
    }
}
