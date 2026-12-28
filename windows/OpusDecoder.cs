using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

// Load the codec bundled with the receiver only when this profile is selected.
// Do not search the working directory or PATH for third-party codec DLLs.
internal sealed class OpusDecoder : IDisposable {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
    [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr module,string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DecodePacket(IntPtr state,byte[] packet,int size,[Out] byte[] pcm);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Destroy(IntPtr state);

    static Create create;
    static DecodePacket decode;
    static Destroy destroy;
    static readonly object sync=new object();
    static readonly Assembly assembly=typeof(OpusDecoder).Assembly;
    public static bool Bundled { get { return assembly.GetManifestResourceInfo("micopus.dll")!=null; } }

    internal static IntPtr LoadBundled(string resourceName){
        byte[] data;
        using(var resource=assembly.GetManifestResourceStream(resourceName)){
            if(resource==null)return IntPtr.Zero;
            using(var reader=new BinaryReader(resource))data=reader.ReadBytes(checked((int)resource.Length));
        }
        string name;
        using(var sha=SHA256.Create())name=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MicRelay","codecs");
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,name+".dll");
        if(!File.Exists(file)){
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                output.Write(data,0,data.Length);
        }
        using(var reader=new BinaryReader(File.OpenRead(file))){
            if(reader.BaseStream.Length!=data.Length || !data.SequenceEqual(reader.ReadBytes(data.Length)))return IntPtr.Zero;
            return LoadLibraryEx(file,IntPtr.Zero,0x800);
        }
    }

    public static bool Prepare(){
        lock(sync){
            if(create!=null)return true;
            if(!Bundled)return false;
            try{
                IntPtr module=LoadBundled("micopus.dll");
                if(module==IntPtr.Zero)return false;
                decode=(DecodePacket)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module,"relay_decode"),typeof(DecodePacket));
                destroy=(Destroy)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module,"relay_destroy"),typeof(Destroy));
                create=(Create)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module,"relay_create"),typeof(Create));
                return true;
            }catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
            catch(ArgumentException){return false;}
            catch(System.Security.SecurityException){return false;}
        }
    }

    IntPtr state;
    public void Decode(byte[] packet,int size,byte[] pcm,bool reset){
        if(pcm.Length!=320 || size<1 || size>1275 || size>packet.Length || create==null)
            throw new InvalidDataException("无效的 Opus 音频帧。");
        if(reset){
            Dispose();
            state=create();
        }
        if(state==IntPtr.Zero || decode(state,packet,size,pcm)!=160)
            throw new InvalidDataException("无法解码 Opus 音频。");
    }
    public void Dispose(){
        if(state!=IntPtr.Zero)destroy(state);
        state=IntPtr.Zero;
    }
}
