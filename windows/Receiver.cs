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

class Receiver {
    Window window;
    TextBox ip;
    TextBlock info,state,pin,device;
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
        ip.TextChanged+=(s,e)=>Get<TextBlock>("Placeholder").Visibility=ip.Text.Length>0?Visibility.Collapsed:Visibility.Visible;
        try{string last=File.ReadAllText(lastFile);if(Link.Private(last))ip.Text=last;}catch{}
        ip.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter&&link==null)Start();};
        connect.Click+=(s,e)=>{if(link==null)Start();else Reset("已断开。请先在手机端点「重新连接」。");};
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
        window.Closing+=(s,e)=>{if(link!=null)link.Cancel();};
        window.Activated+=(s,e)=>{if(link==null)Detect();};
        DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        timer.Tick+=(s,e)=>Meter();timer.Start();
        Reset("在手机上打开「随声麦」，把手机显示的地址填到上方。两台设备需接入同一局域网。");
        ip.Focus();ip.SelectAll();
    }
    bool Detect(){
        bool ok=Cable.Find()>=0;
        device.Text=ok?"已检测到 VB-CABLE":"未检测到 VB-CABLE";
        device.Foreground=ok?green:warn;return ok;
    }
    void Meter(){
        int level=link==null?0:link.Level;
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
        ip.IsEnabled=true;connect.Content="连接手机";
        pair.Visibility=Visibility.Collapsed;
        confirm.IsEnabled=true;confirm.Content="配对码一致，确认接收";
        if(Detect())Status("等待连接",message,gray);
        else Status("需要虚拟声卡","请安装 VB-CABLE 并重启电脑，再打开接收器。",warn);
    }
    void Start(){
        if(!Detect()){Reset("");return;}
        string address=ip.Text.Trim();
        if(!Link.Private(address)){
            Status("请检查手机地址","请按手机页面输入完整的局域网 IPv4 地址，数字间使用英文句点。",warn);ip.Focus();ip.SelectAll();return;
        }
        ip.IsEnabled=false;connect.Content="断开连接";
        Status("正在连接","请保持手机端在前台。",gray);
        Link active=link=new Link{Address=IPAddress.Parse(address),Gain=(int)gain.Value};
        active.Show=(mode,value)=>window.Dispatcher.BeginInvoke(new Action(()=>{
            if(link!=active)return;
            switch(mode){
            case "pair":
                Status("核对配对码","请比较下方三组字符与手机显示的配对码。仅在完全一致时确认。",green);
                pin.Text=value;pair.Visibility=Visibility.Visible;break;
            case "wait":
                Status("等待手机开麦","请在手机上点击「配对码一致，开启麦克风」，并允许录音权限。",green);break;
            case "live":
                pair.Visibility=Visibility.Collapsed;
                Status("正在接收","现在可以在 Skydive 中打开麦克风。请保持手机端在前台。",green);
                try{Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lastFile));File.WriteAllText(lastFile,address);}catch{}
                break;
            case "mute":
                pair.Visibility=Visibility.Collapsed;
                Status("手机已静音","点击手机上的「恢复传音」即可继续。",warn);break;
            case "end":Reset(value);break;
            }
        }));
        new Thread(active.Run){IsBackground=true}.Start();
    }
}
