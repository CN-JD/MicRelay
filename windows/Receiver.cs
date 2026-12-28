using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Net;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyVersion("1.7.0.0")]

class Receiver {
    Window window;
    TextBox ip;
    TextBlock info,state,pin,device,stats;
    bool disposed,discovering,allowAuto=true,manualInput;
    int searches;
    readonly Stopwatch speed=Stopwatch.StartNew();
    long bytes;
    int previousLevel=-1;
    Button connect,confirm;
    Slider gain;
    StackPanel pair;
    Link link;
    Rectangle[] bars=new Rectangle[32];
    Brush green=ColorBrush("#006D60"),gray=ColorBrush("#879EA6"),empty=ColorBrush("#E0EAED"),warn=ColorBrush("#BB6411");
    static Brush ColorBrush(string col){return (Brush)new BrushConverter().ConvertFromString(col);}
    string lastFile=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MicRelay","last-ip.txt");
    T Get<T>(string name){return (T)window.FindName(name);}
    [STAThread] public static void Main(){
        var app=new Application();
        var ui=new Receiver();
        ui.Init();
        app.Run(ui.window);
    }
    void Init(){
        using(Stream s=Assembly.GetExecutingAssembly().GetManifestResourceStream("window"))
            window=(Window)XamlReader.Load(s);
        ip=Get<TextBox>("Ip");info=Get<TextBlock>("Info");state=Get<TextBlock>("State");device=Get<TextBlock>("Device");
        pin=Get<TextBlock>("Pin");pair=Get<StackPanel>("Pair");gain=Get<Slider>("Gain");
        connect=Get<Button>("Connect");confirm=Get<Button>("Confirm");
        stats=Get<TextBlock>("Stats");
        Get<Button>("Forget").Click+=(s,e)=>{
            allowAuto=false;
            try{
                Trust.Forget();Get<Button>("Forget").Visibility=Visibility.Collapsed;
                Get<TextBlock>("Discovery").Text="已忘记设备，下次连接请重新配对。";
            }catch(Exception){info.Text="无法移除配对记录，请检查本机权限。";}
        };
        ip.TextChanged+=(s,e)=>Get<TextBlock>("Placeholder").Visibility=ip.Text.Length>0?Visibility.Collapsed:Visibility.Visible;
        try{string last=File.ReadAllText(lastFile);if(Link.Private(last))ip.Text=last;}catch{}
        ip.TextChanged+=(s,e)=>{if(ip.IsKeyboardFocused)manualInput=true;};
        ip.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter&&link==null)Start();};
        connect.Click+=(s,e)=>{if(link==null)Start();else {allowAuto=false;Reset("已断开。请先在手机端点「重新连接」。");}};
        confirm.Click+=(s,e)=>{
            if(link==null)return;
            confirm.IsEnabled=false;confirm.Content="已确认，等待手机开麦";
            link.Confirmed=true;
            info.Text="请在手机端核对配对码并点「开启麦克风」。";
        };
        Get<Button>("Sound").Click+=(s,e)=>{try{Process.Start(new ProcessStartInfo("ms-settings:sound"){UseShellExecute=true});}catch{info.Text="请按 Win + I，进入「系统 → 声音」。";}};
        gain.ValueChanged+=(s,e)=>{
            Get<TextBlock>("Pct").Text=((int)gain.Value)+"%";
            if(link!=null)link.Gain=(int)gain.Value;
        };
        for(int i=0;i<bars.Length;i++){
            bars[i]=new Rectangle{Fill=empty,RadiusX=2.5,RadiusY=2.5,Margin=new Thickness(0,0,3,0)};
            Get<Panel>("Meter").Children.Add(bars[i]);
        }
        window.Closing+=(s,e)=>{disposed=true;if(link!=null)link.Cancel();};
        window.Activated+=(s,e)=>{if(link==null)Detect();};
        DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        timer.Tick+=(s,e)=>{
            int period=link==null || window.WindowState==WindowState.Minimized?1000:link.BufferMs==0?250:65;
            if(timer.Interval.TotalMilliseconds!=period)timer.Interval=TimeSpan.FromMilliseconds(period);
            if(window.WindowState!=WindowState.Minimized)Meter();
        };
        timer.Start();
        Reset("在手机上打开「随声麦」，把手机显示的地址填到上方。两台设备需接入同一局域网。");
        ip.Focus();ip.SelectAll();
        var scan=new DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
        scan.Tick+=(s,e)=>Discover();
        scan.Start();Discover();
    }
    void Discover(){
        if(disposed || link!=null || discovering || manualInput || !allowAuto)return;
        var saved=Trust.Load();
        if(saved!=null)Array.Clear(saved.Secret,0,saved.Secret.Length);
        if(saved==null && searches>=4)return;
        discovering=true;searches++;
        ThreadPool.QueueUserWorkItem(_=>{
            var found=Discovery.Find(saved==null?null:saved.Instance,1600);
            window.Dispatcher.BeginInvoke(new Action(()=>{
                discovering=false;
                if(disposed || link!=null || manualInput || !allowAuto)return;
                if(found!=null){
                    ip.Text=found.ToString();manualInput=false;
                    Get<TextBlock>("Discovery").Text="已发现手机 · 首次连接需核对配对码";
                }else Get<TextBlock>("Discovery").Text="若未发现手机，可输入手机显示的地址";
                if(saved!=null && (found!=null || searches==1) && Link.Private(ip.Text))Start(true);
            }));
        });
    }
    bool Detect(){
        bool ok=Cable.Find()>=0;
        device.Text=ok?"已检测到 VB-CABLE":"未检测到 VB-CABLE";
        device.Foreground=ok?green:warn;return ok;
    }
    void Meter(){
        if(link!=null && link.Confirmed && speed.ElapsedMilliseconds>=1000){
            long total=Interlocked.Read(ref link.AudioBytes);
            double rate=(total-bytes)*8.0/speed.ElapsedMilliseconds;
            speed.Restart();bytes=total;
            if(link.TrustSaveFailed)Get<TextBlock>("Discovery").Text="未能保存设备，下次连接需重新配对";
            AudioProfile format=link.Format;
            string codec=format==AudioProfile.Opus?"Opus 10 ms":format==AudioProfile.Fast?"PCM 10 ms":"PCM 20 ms";
            stats.Text=(link.Udp?"UDP":"TCP")+"   ·   "+codec+"   ·   "+rate.ToString("0.#")+" kbps"+
                (link.BufferMs>0?"   ·   目标 "+link.BufferMs+" ms":"");
            stats.ToolTip=(link.EventRender?"事件驱动 WASAPI":"兼容输出")+"，补偿 "+link.Concealed+" 帧，缓冲耗尽 "+link.Underruns+" 次，清理 "+link.Trimmed+" 帧。目标缓冲不等于端到端延迟。";
        }
        int level=link==null?0:link.Level;
        if(level==previousLevel)return;
        previousLevel=level;
        double db=20*Math.Log10(Math.Max(1,level)/32768.0);
        int n=(int)Math.Max(0,Math.Round((db+60)*bars.Length/60));
        Get<TextBlock>("Db").Text=level<10?"— dBFS":db.ToString("0")+" dBFS";
        for(int i=0;i<bars.Length;i++)bars[i].Fill=i>=n?empty:i>28?warn:green;
    }
    void Status(string head,string detail,Brush color){
        state.Text=head;info.Text=detail;Get<Ellipse>("Dot").Fill=color;
    }
    void Reset(string message){
        if(link!=null){link.Cancel();link=null;}
        ip.IsEnabled=true;
        var saved=Trust.Load();
        Get<Button>("Forget").Visibility=saved==null?Visibility.Collapsed:Visibility.Visible;
        if(saved!=null)Array.Clear(saved.Secret,0,saved.Secret.Length);
        connect.Content="连接手机";
        stats.Text="自动选择传输方式 · 16 kHz 单声道";
        stats.ToolTip="目标缓冲不代表端到端延迟。";
        Meter();
        pair.Visibility=Visibility.Collapsed;
        confirm.IsEnabled=true;confirm.Content="配对码一致，确认接收";
        if(Detect())Status("等待连接",message,gray);
        else Status("需要虚拟声卡","请安装 VB-CABLE 并重启电脑，再打开接收器。",warn);
    }
    void Start(bool automatic=false){
        if(!Detect()){Reset("");return;}
        string address=ip.Text.Trim();
        if(!Link.Private(address)){
            Status("请检查手机地址","请按手机页面输入完整的局域网 IPv4 地址，数字间使用英文句点。",warn);ip.Focus();ip.SelectAll();return;
        }
        ip.IsEnabled=false;
        if(!automatic)allowAuto=false;
        Get<Button>("Forget").Visibility=Visibility.Collapsed;
        Get<TextBlock>("Discovery").Text="自动协商 · 优先加密 UDP，支持 TCP 回退";
        connect.Content="断开连接";
        bytes=0;speed.Restart();
        Status("正在连接","请保持手机端在前台。",gray);
        Link active=link=new Link{Address=IPAddress.Parse(address),Gain=(int)gain.Value,Remember=true,Auto=automatic};
        bool saved=false;
        active.Show=(mode,value)=>window.Dispatcher.BeginInvoke(new Action(()=>{
            if(link!=active)return;
            if(mode!="pair" && mode!="wait" && mode!="end"){
                pair.Visibility=Visibility.Collapsed;
                if(!saved && mode!="retry"){
                    saved=true;allowAuto=false;
                    try{Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lastFile));File.WriteAllText(lastFile,active.Address.ToString());}catch{}
                }
            }
            switch(mode){
            case "pair":
                Status("核对配对码","请比较下方三组字符与手机显示的配对码。确认后会记住这台手机。",green);
                pin.Text=value;pair.Visibility=Visibility.Visible;break;
            case "wait":
                Status("等待手机开麦","请在手机上点击「配对码一致，开启麦克风」，并允许录音权限。",green);break;
            case "live":
                Status("正在接收",value=="smart"?"智能省电 · 电脑停止录音后，手机会自动待机。":"持续传音 · 请在 Skydive 或录音软件中选择 CABLE Output。",green);
                break;
            case "standby":
                Status("智能待机","手机麦克风已关闭。应用开始使用 CABLE Output 时会自动开麦。",green);
                break;
            case "retry":
                Status("正在自动重连","请保持手机和电脑在原局域网。正在按原设备身份恢复连接。",warn);
                break;
            case "quiet":
                Status("正在接收","智能省电 · 手机仍在收音，安静时减少传输。",green);
                break;
            case "unsupported":
                Status("无法检测录音状态","手机保持关麦。请检查 CABLE Output，或在手机上切换到持续传音。",warn);
                break;
            case "mute":
                Status("手机已静音","点击手机上的「恢复传音」即可继续。",warn);break;
            case "end":Reset(value);break;
            }
        }));
        new Thread(active.Run){IsBackground=true}.Start();
    }
}
