using System;
using System.Runtime.InteropServices;

internal sealed class WaveCable : IDisposable {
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
    static void Check(int error){if(error!=0)throw new InvalidOperationException("无法写入 VB-CABLE，请检查设备状态或重启电脑。");}
    public WaveCable(){
        int id=Find();if(id<0)throw new InvalidOperationException("未找到 VB-CABLE，请先安装驱动并重启电脑。");
        Format fmt=new Format{tag=1,channels=1,samplesPerSec=16000,bytesPerSec=32000,align=2,bits=16};
        Check(waveOutOpen(out device,id,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
        try {
            uint actual;Check(waveOutGetID(device,out actual));
            if(!IsCable((int)actual))throw new InvalidOperationException("音频设备已更换，请重新连接。");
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
