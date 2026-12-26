package local.mic.relay;
import android.app.Activity;
import android.os.Bundle;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.net.*;
import android.media.*;
import android.security.keystore.*;
import android.view.*;
import android.widget.*;
import android.content.pm.PackageManager;
import android.Manifest;
import java.io.*;
import java.security.*;
import java.security.spec.ECGenParameterSpec;
import java.net.*;
import java.util.*;
import javax.net.ssl.*;

public class MainActivity extends Activity {
    final int ink=0xff132d38, dim=0xff506674, green=0xff006d60, white=0xffffffff;
    LinearLayout page, card;
    TextView title, address, code, hint, meterText;
    Button act, end, dimButton;
    View curtain;
    ScrollView root;
    volatile boolean dark;
    float previousBrightness;
    int previousUi;
    Level meter;
    volatile Session session;
    int phase;
    int dp(int x){return Math.round(x*getResources().getDisplayMetrics().density);}
    GradientDrawable box(int c,int radius){
        GradientDrawable b=new GradientDrawable(); b.setColor(c); b.setCornerRadius(dp(radius));return b;
    }
    void add(LinearLayout parent,View view,int margin,int height){
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,height>0?dp(height):-2);
        lp.topMargin=dp(margin);parent.addView(view,lp);
    }
    TextView label(LinearLayout parent,String s,int size,int color,int space,boolean bold){
        TextView t=new TextView(this);t.setText(s);t.setTextColor(color);t.setTextSize(size);t.setGravity(Gravity.CENTER);
        if(bold)t.setTypeface(Typeface.DEFAULT_BOLD);
        add(parent,t,space,0);return t;
    }
    Button button(){
        Button b=new Button(this);b.setTextSize(17);b.setTypeface(Typeface.DEFAULT_BOLD);b.setStateListAnimator(null);
        add(page,b,14,55);return b;
    }
    class Level extends View {
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        int count;
        Level(){super(MainActivity.this);}
        void peak(int v){count=Math.max(count-3,(int)(28*Math.sqrt(v/32768.0))); if(v<0)count=0; invalidate();}
        protected void onDraw(Canvas c){
            float w=getWidth()/28f;
            for(int i=0;i<28;i++){
                p.setColor(i<count?(i>24?0xffe5a535:green):0xffdfe9ea);
                c.drawRoundRect(w*i+1,0,w*(i+1)-dp(3),getHeight(),dp(3),dp(3),p);
            }
        }
    }
    public void onCreate(Bundle saved){
        super.onCreate(saved);
        root=new ScrollView(this);root.setFitsSystemWindows(true);
        page=new LinearLayout(this);page.setOrientation(LinearLayout.VERTICAL);
        page.setPadding(dp(24),dp(26),dp(24),dp(26));root.addView(page);
        label(page,"随声麦    /    ANDROID",14,green,4,true);
        title=label(page,"准备连接",28,ink,15,true);
        card=new LinearLayout(this);card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(box(white,22));card.setPadding(dp(15),dp(22),dp(15),dp(24));add(page,card,24,0);
        label(card,"手机 Wi-Fi 地址",14,dim,0,false);
        address=label(card,"—",27,ink,6,true);
        code=label(card,"等待电脑连接",18,green,16,true);
        code.setTypeface(Typeface.MONOSPACE,Typeface.BOLD);
        meter=new Level();add(card,meter,24,28);
        meterText=label(card,"麦克风关闭",13,dim,10,false);
        hint=label(page,"",15,dim,18,false);hint.setMinLines(2);hint.setLineSpacing(dp(3),1);
        act=button();act.setTextColor(white);act.setBackground(box(green,17));
        dimButton=button();dimButton.setText("黑屏省电  ·  双击恢复");
        dimButton.setTextColor(white);dimButton.setBackground(box(ink,17));
        dimButton.setOnClickListener(v->blackout(true));
        end=button();end.setText("断开连接");end.setTextColor(ink);end.setBackground(box(0xffdfe9ee,17));
        label(page,"仅前台使用  ·  切到后台或锁屏将断开",13,dim,20,false);
        act.setOnClickListener(v->action());
        end.setOnClickListener(v->finishSession("已断开。点击下方按钮重新连接。"));
        setContentView(root);
        curtain=new View(this);
        curtain.setBackgroundColor(Color.BLACK);
        curtain.setVisibility(View.GONE);
        curtain.setContentDescription("黑屏省电中，双击恢复显示");
        curtain.setOnClickListener(v->blackout(false));
        GestureDetector taps=new GestureDetector(this,new GestureDetector.SimpleOnGestureListener(){
            public boolean onDown(MotionEvent e){return true;}
            public boolean onDoubleTapEvent(MotionEvent e){
                if(e.getActionMasked()==MotionEvent.ACTION_UP)curtain.performClick();
                return true;
            }
        });
        curtain.setOnTouchListener((v,e)->{taps.onTouchEvent(e);return true;});
        addContentView(curtain,new ViewGroup.LayoutParams(-1,-1));
        start();
    }
    void blackout(boolean enabled){
        if(dark==enabled || (enabled && phase!=4 && phase!=5))return;
        dark=enabled;
        Window window=getWindow();
        WindowManager.LayoutParams p=window.getAttributes();
        View decor=window.getDecorView();
        if(enabled){
            previousBrightness=p.screenBrightness;
            previousUi=decor.getSystemUiVisibility();
        }
        curtain.setVisibility(enabled?View.VISIBLE:View.GONE);
        root.setVisibility(enabled?View.INVISIBLE:View.VISIBLE);
        // Keep the display awake. Only dim this Activity, never change system settings.
        p.screenBrightness=enabled?0.01f:previousBrightness;
        window.setAttributes(p);
        if(android.os.Build.VERSION.SDK_INT>=30){
            WindowInsetsController bars=window.getInsetsController();
            if(bars!=null){
                if(enabled){
                    bars.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                    bars.hide(WindowInsets.Type.systemBars());
                }else{
                    bars.show(WindowInsets.Type.systemBars());
                    bars.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_DEFAULT);
                }
            }
        }else{
            decor.setSystemUiVisibility(enabled?View.SYSTEM_UI_FLAG_FULLSCREEN
                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY:previousUi);
        }
    }
    @Override public void onBackPressed(){
        if(dark)blackout(false);else super.onBackPressed();
    }
    void screen(int n,String t,String help,String caption){
        phase=n;title.setText(t);hint.setText(help);
        act.setText(caption);act.setVisibility(caption.isEmpty()?View.GONE:View.VISIBLE);
        end.setVisibility(n==0?View.GONE:View.VISIBLE);
        dimButton.setVisibility(n==4||n==5?View.VISIBLE:View.GONE);
        meter.peak(-1);meterText.setText(n==4?"实时音量":n==5?"已静音":"麦克风关闭");
    }
    void start(){
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        address.setText("—");code.setText("正在获取地址");
        screen(1,"准备连接","请将手机与电脑连接到同一局域网。","");
        Session s=new Session();session=s;s.start();
    }
    void finishSession(String msg){
        blackout(false);
        Session s=session;session=null;
        if(s!=null)s.cancel();
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        code.setText("未连接");screen(0,"麦克风已关闭",msg,"重新连接");
    }
    protected void onStop(){
        if(session!=null)finishSession("已离开前台。回到这里即可重新连接。");
        super.onStop();
    }
    void action(){
        Session s=session;
        if(phase==0){start();return;}
        if(s==null)return;
        if(phase==2 || phase==5){
            if(checkSelfPermission(Manifest.permission.RECORD_AUDIO)!=PackageManager.PERMISSION_GRANTED){
                requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO},7);return;
            }
            screen(3,"等待电脑确认","请在电脑端核对配对码，点「确认接收」。","");
            s.approved=true;s.mute=false;
        } else if(phase==4){
            s.mute=true;screen(5,"已静音","配对保持连接，手机已暂停收音。","恢复传音");
        }
    }
    public void onRequestPermissionsResult(int rc,String[] p,int[] grants){
        super.onRequestPermissionsResult(rc,p,grants);
        if(rc==7 && (phase==2||phase==5)){
            if(grants.length>0 && grants[0]==PackageManager.PERMISSION_GRANTED)action();
            else hint.setText("需要麦克风权限。请到系统设置 → 应用管理 → 随声麦 → 权限管理中允许录音。");
        }
    }
    InetAddress wifi(){
        ConnectivityManager cm=(ConnectivityManager)getSystemService(CONNECTIVITY_SERVICE);
        for(Network n:cm.getAllNetworks()){
            NetworkCapabilities caps=cm.getNetworkCapabilities(n);
            LinkProperties link=cm.getLinkProperties(n);
            if(caps==null||link==null||!caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI))continue;
            for(LinkAddress a:link.getLinkAddresses()){
                InetAddress ip=a.getAddress();
                if(ip instanceof Inet4Address && ip.isSiteLocalAddress())return ip;
            }
        }
        return null;
    }
    class Session extends Thread {
        volatile boolean approved,mute,closed;
        volatile SSLServerSocket server;
        volatile SSLSocket sock;
        byte[] cert;
        SSLContext context() throws Exception {
            KeyStore ks=KeyStore.getInstance("AndroidKeyStore");ks.load(null);
            String name="mic-tls-key";
            if(!ks.containsAlias(name)){
                KeyPairGenerator gen=KeyPairGenerator.getInstance("EC","AndroidKeyStore");
                gen.initialize(new KeyGenParameterSpec.Builder(name,KeyProperties.PURPOSE_SIGN|KeyProperties.PURPOSE_VERIFY)
                    .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_NONE,KeyProperties.DIGEST_SHA256,KeyProperties.DIGEST_SHA384,KeyProperties.DIGEST_SHA512)
                    .setCertificateSubject(new javax.security.auth.x500.X500Principal("CN=MicRelay"))
                    .setCertificateNotAfter(new Date(System.currentTimeMillis()+20L*365*86400000)).build());
                gen.generateKeyPair();
            }
            cert=ks.getCertificate(name).getEncoded();
            KeyManagerFactory km=KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
            km.init(ks,null);SSLContext ctx=SSLContext.getInstance("TLS");ctx.init(km.getKeyManagers(),null,null);
            return ctx;
        }
        void ui(Runnable r){runOnUiThread(()->{if(session==this&&!closed)r.run();});}
        void cancel(){closed=true;interrupt();new Thread(()->shutdown()).start();}
        void shutdown(){
            try{if(server!=null)server.close();}catch(IOException ignored){}
            try{if(sock!=null)sock.close();}catch(IOException ignored){}
        }
        public void run(){
            String failure="无法准备连接，请检查 Wi-Fi 后重试。";
            try{
                InetAddress ip=wifi();
                if(ip==null){failure="未找到局域网地址。请先连上与电脑相同的 Wi-Fi。";return;}
                failure="无法建立加密服务，请重新连接或查看系统网络权限。";
                SSLContext tls=context();
                server=(SSLServerSocket)tls.getServerSocketFactory().createServerSocket();
                server.setReuseAddress(true);server.bind(new InetSocketAddress(ip,42861),1);server.setSoTimeout(1000);
                ui(()->{
                    address.setText(ip.getHostAddress());code.setText("等待电脑连接");
                    screen(1,"连接电脑","打开电脑端「随声麦」，输入上方手机地址，点击「连接手机」。","");
                });
                failure="连接已中断。请检查两台设备是否在同一个局域网。";
                while(!closed && sock==null)try{sock=(SSLSocket)server.accept();}catch(SocketTimeoutException ignore){}
                if(closed)return;
                server.close();sock.setTcpNoDelay(true);sock.setSoTimeout(6500);
                sock.setEnabledProtocols(new String[]{"TLSv1.2"});sock.startHandshake();
                DataInputStream in=new DataInputStream(sock.getInputStream());OutputStream out=sock.getOutputStream();
                if(in.readInt()!=0x524d3031)throw new IOException();
                byte[] client=new byte[16],phone=new byte[16];in.readFully(client);
                new SecureRandom().nextBytes(phone);out.write(phone);
                MessageDigest hash=MessageDigest.getInstance("SHA-256");hash.update(cert);hash.update(client);
                byte[] h=hash.digest(phone);
                String match=String.format(Locale.US,"%02X%02X  %02X%02X  %02X%02X",h[0],h[1],h[2],h[3],h[4],h[5]);
                ui(()->{
                    code.setText(match);
                    screen(2,"核对配对码","请核对电脑显示的三组字符。完全一致才可开启麦克风。","配对码一致，开启麦克风");
                });
                failure="电脑已断开或确认超时，请重新连接。";
                sock.setSoTimeout(120000);
                if(in.read()!=89)return;
                sock.setSoTimeout(5500);
                // A lost Wi-Fi link can leave an outgoing TCP write buffered for minutes.
                // Stop the capture session promptly unless the receiver is still reading.
                new Thread(()->{
                    try {while(!closed && in.read()==75){}}
                    catch(IOException ignored){}
                    finally{ui(()->finishSession("电脑已断开，请检查网络后重新连接。"));}
                }).start();

                for(int i=0;!approved&&!closed&&i<450;i++){out.write(0);Thread.sleep(250);}
                if(!approved||closed)return;
                failure="连接已断开。请检查电脑接收器和手机 Wi-Fi。";
                android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);
                byte[] frame=new byte[641];frame[0]=1;
                while(!closed){
                    if(mute){out.write(2);Thread.sleep(100);continue;}
                    failure="无法使用麦克风。请检查录音权限或关闭其他正在录音的应用。";
                    int min=AudioRecord.getMinBufferSize(16000,AudioFormat.CHANNEL_IN_MONO,AudioFormat.ENCODING_PCM_16BIT);
                    AudioRecord mic=new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION,16000,
                        AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT,Math.max(min,3840));
                    try{
                        mic.startRecording();
                        if(mic.getRecordingState()!=AudioRecord.RECORDSTATE_RECORDING)throw new IOException();
                        ui(()->{if(!mute)screen(4,"正在传音","对着手机说话，观察电脑音量条。请保持此页面在前台。","静音");});
                        failure="连接已断开。请检查电脑接收器和手机 Wi-Fi。";
                        int ticks=0;
                        while(!closed&&!mute){
                            int got=mic.read(frame,1,640,AudioRecord.READ_BLOCKING);
                            if(got!=640)throw new IOException();
                            if(mute||closed)break;
                            out.write(frame);
                            if(!dark && ++ticks%4==0){
                                int peak=0;
                                for(int i=1;i<641;i+=2)peak=Math.max(peak,Math.abs((frame[i]&255)|(frame[i+1]<<8)));
                                final int value=peak;ui(()->{if(phase==4)meter.peak(value);});
                            }
                        }
                    } finally {mic.release();}
                }
            }catch(Exception e){android.util.Log.w("MicRelay",e.toString());}
            finally{
                final String msg=failure;
                ui(()->finishSession(msg)); shutdown();
            }
        }
    }
}
