package local.mic.relay;
import android.app.Activity;
import android.app.AlertDialog;
import android.os.Bundle;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.view.*;
import android.widget.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.Manifest;
import android.os.Build;
import android.os.IBinder;
import android.provider.Settings;
import static local.mic.relay.RelayService.State.*;

public class MainActivity extends Activity implements RelayService.Listener,ServiceConnection {
    final int ink=0xff132d38, dim=0xff506674, green=0xff006d60, white=0xffffffff;
    LinearLayout page, card;
    TextView title, address, code, hint, meterText, modeHelp, footer;
    RadioButton continuousMode, smartMode;
    Button act, end, dimButton, forget;
    View curtain;
    ScrollView root;
    boolean dark;
    float previousBrightness;
    int previousUi;
    Level meter;
    private RelayService relay;
    private boolean bound,autoListen=true;
    private long permissionSession;
    private static final int PERMISSIONS=7;
    private TextView statusReport;
    private AlertDialog statusDialog;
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
        add(page,b,10,52);return b;
    }
    private RadioButton modeOption(RadioGroup group,String name,boolean smart){
        RadioButton option=new RadioButton(this);
        option.setId(View.generateViewId());
        option.setButtonDrawable(null);
        option.setBackground(null);
        option.setText(name);
        option.setTextSize(15);
        option.setTextColor(dim);
        option.setGravity(Gravity.CENTER);
        option.setMinHeight(dp(48));
        option.setPadding(dp(4),dp(4),dp(4),dp(4));
        option.setEnabled(false);
        option.setOnCheckedChangeListener((view,checked)->{
            view.setBackground(checked?box(green,13):null);
            view.setTextColor(checked?white:dim);
            view.setTypeface(checked?Typeface.DEFAULT_BOLD:Typeface.DEFAULT);
        });
        option.setOnClickListener(v->{if(relay!=null && relay.smart!=smart)relay.setSmart(smart);});
        group.addView(option,new RadioGroup.LayoutParams(0,-2,1));
        return option;
    }
    private void updateMode(){
        boolean smart=relay!=null && relay.smart;
        continuousMode.setEnabled(relay!=null);
        smartMode.setEnabled(relay!=null);
        (smart?smartMode:continuousMode).setChecked(true);
        if(relay!=null && relay.isMuted())modeHelp.setText("切换模式会保持静音，点「恢复传音」后生效");
        else modeHelp.setText(smart?"电脑用麦时才收音，安静时减少传输":"连接后持续收音，直到静音或断开连接");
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
        page.setPadding(dp(24),dp(16),dp(24),dp(16));root.addView(page);
        LinearLayout header=new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        add(page,header,0,48);
        TextView brand=label(header,"随声麦    /    ANDROID",14,green,0,true);
        brand.setGravity(Gravity.START|Gravity.CENTER_VERTICAL);
        brand.setLayoutParams(new LinearLayout.LayoutParams(0,-1,1));
        Button statusButton=new Button(this);
        statusButton.setText("顶部状态");
        statusButton.setContentDescription("顶部状态，查看超级岛和实时更新");
        statusButton.setTextSize(14);
        statusButton.setTextColor(green);
        statusButton.setStateListAnimator(null);
        statusButton.setBackground(box(0xffdeefea,18));
        statusButton.setOnClickListener(v->showStatus());
        statusButton.setPadding(dp(12),0,dp(12),0);
        header.addView(statusButton,new LinearLayout.LayoutParams(-2,dp(48)));
        title=label(page,"准备连接",28,ink,8,true);
        card=new LinearLayout(this);card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(box(white,22));card.setPadding(dp(15),dp(15),dp(15),dp(15));add(page,card,14,0);
        label(card,"手机 Wi-Fi 地址",14,dim,0,false);
        address=label(card,"—",27,ink,3,true);
        code=label(card,"等待电脑连接",18,green,10,true);
        code.setTypeface(Typeface.MONOSPACE,Typeface.BOLD);
        meter=new Level();add(card,meter,14,24);
        meterText=label(card,"麦克风关闭",13,dim,6,false);
        RadioGroup modes=new RadioGroup(this);
        modes.setOrientation(LinearLayout.HORIZONTAL);
        modes.setBackground(box(0xffdfe9ee,17));
        modes.setPadding(dp(4),dp(4),dp(4),dp(4));
        add(page,modes,14,0);
        smartMode=modeOption(modes,"智能省电",true);
        continuousMode=modeOption(modes,"持续传音",false);
        modeHelp=label(page,"",13,dim,6,false);
        hint=label(page,"",15,ink,12,false);hint.setMinLines(2);hint.setLineSpacing(dp(3),1);
        act=button();act.setTextColor(white);act.setBackground(box(green,17));
        dimButton=button();dimButton.setText("黑屏省电  ·  双击恢复");
        dimButton.setTextColor(white);dimButton.setBackground(box(ink,17));
        dimButton.setOnClickListener(v->blackout(true));
        end=button();end.setText("断开连接");end.setTextColor(ink);end.setBackground(box(0xffdfe9ee,17));
        footer=label(page,"",13,dim,12,false);
        act.setOnClickListener(v->action());
        end.setOnClickListener(v->{if(relay!=null)relay.disconnect();});
        forget=button();forget.setText("忘记已配对的电脑");
        forget.setTextSize(14);forget.setTextColor(dim);forget.setBackgroundColor(Color.TRANSPARENT);
        forget.setOnClickListener(v->new AlertDialog.Builder(this).setTitle("忘记电脑？")
            .setMessage("将断开当前连接。下次使用时需要重新核对配对码。")
            .setNegativeButton("取消",null).setPositiveButton("忘记",(d,w)->{if(relay!=null)relay.forget();}).show());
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
        screen("准备连接","请将手机与电脑连接到同一局域网。","");
    }
    void blackout(boolean enabled){
        if(dark==enabled || (enabled && !connected()))return;
        dark=enabled;
        if(relay!=null)relay.setMetering(!dark);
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
        updateScreenTimeout();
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
    @Override protected void onStart(){
        super.onStart();
        bound=bindService(new Intent(this,RelayService.class),this,BIND_AUTO_CREATE);
        if(!bound)screen("连接服务不可用","请重新打开随声麦。","");
    }

    @Override public void onServiceConnected(ComponentName name,IBinder binder){
        relay=((RelayService.LocalBinder)binder).service();
        relay.attach(this,autoListen);
    }

    @Override public void onServiceDisconnected(ComponentName name){
        relay=null;
        blackout(false);
        screen("麦克风已关闭","连接服务已停止，请重新打开随声麦。","");
    }

    @Override protected void onDestroy(){
        if(statusDialog!=null)statusDialog.dismiss();
        super.onDestroy();
    }

    private void showStatus(){
        if(statusDialog!=null)return;
        ScrollView scroll=new ScrollView(this);
        LinearLayout body=new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(22),dp(22),dp(22),dp(6));
        scroll.addView(body);
        label(body,"顶部状态",22,ink,0,true);
        statusReport=label(body,"正在检查通知设置…",14,dim,12,false);
        statusReport.setGravity(Gravity.START);
        statusReport.setLineSpacing(dp(3),1);
        label(body,"超级岛样式预览",14,ink,20,true);
        LinearLayout chip=new LinearLayout(this);
        chip.setGravity(Gravity.CENTER_VERTICAL);
        chip.setBackground(box(0xff101517,24));
        chip.setPadding(dp(12),0,dp(14),0);
        LinearLayout.LayoutParams pill=new LinearLayout.LayoutParams(dp(176),dp(46));
        pill.gravity=Gravity.CENTER;
        pill.topMargin=dp(10);
        body.addView(chip,pill);
        ImageView glyph=new ImageView(this);
        chip.addView(glyph,new LinearLayout.LayoutParams(dp(26),dp(26)));
        TextView summary=label(chip,"",16,white,0,true);
        summary.setGravity(Gravity.END|Gravity.CENTER_VERTICAL);
        summary.setLayoutParams(new LinearLayout.LayoutParams(0,-1,1));
        Button toggle=new Button(this);
        toggle.setTextSize(14);
        toggle.setTextColor(green);
        toggle.setBackground(box(0xffdeefea,16));
        toggle.setStateListAnimator(null);
        add(body,toggle,12,48);
        // Purely illustrative. These views have no microphone or session controls.
        boolean[] muted={relay!=null && relay.state==MUTED};
        Runnable preview=()->{
            glyph.setImageResource(muted[0]?R.drawable.status_muted:R.drawable.status_live);
            summary.setText(TopStatus.label(muted[0]));
            summary.setTextColor(muted[0]?0xffffca7a:0xff85ebc5);
            toggle.setText(muted[0]?"预览传音状态":"预览静音状态");
        };
        preview.run();
        toggle.setOnClickListener(v->{muted[0]=!muted[0];preview.run();});
        label(body,"预览不会开麦或改变连接。实际样式由系统决定。",12,dim,10,false);
        statusDialog=new AlertDialog.Builder(this).setView(scroll)
            .setNeutralButton("通知设置",(dialog,id)->openNotificationSettings())
            .setPositiveButton("完成",null).create();
        statusDialog.setOnDismissListener(dialog->{statusReport=null;statusDialog=null;});
        statusDialog.show();
        updateStatusReport();
        if(relay!=null)relay.refreshStatus();
    }

    private void updateStatusReport(){
        if(statusReport==null || relay==null || relay.status==null)return;
        TopStatus s=relay.status;
        StringBuilder report=new StringBuilder();
        if(s.xiaomi){
            report.append(Build.MODEL).append(" · Android ").append(Build.VERSION.RELEASE).append("\n");
            if(s.protocol<3)report.append("未检测到小米超级岛协议。");
            else if(s.business.isEmpty())report.append("系统支持超级岛协议。此安装包未配置小米授权。");
            else if(!s.notifications)report.append("系统支持超级岛协议。请先允许通知。");
            else if(!s.focusAllowed)report.append("小米焦点通知不可用，请检查应用授权和系统开关。");
            else if(relay.islandExpired())report.append("本次连接已达到超级岛展示时限。");
            else report.append("可请求小米超级岛。");
            report.append("\n\n");
        }
        if(!s.notifications)report.append("通知未开启。允许通知后，可在后台查看麦克风状态。");
        else if(s.mode==TopStatus.Mode.XIAOMI)report.append(relay.islandExpired()
            ?"连接仍在继续，可从通知栏操作。":"传音后，展开可静音或断开连接。");
        else if(s.mode==TopStatus.Mode.LIVE_UPDATE)report.append("系统允许 Android 实时更新。传音时会请求显示顶部状态。");
        else if(s.promotion==TopStatus.Promotion.DISABLED)report.append("当前使用普通通知。可在通知设置中检查「实时更新」。");
        else if(s.promotion==TopStatus.Promotion.CHANNEL_MIN)report.append("「麦克风连接」通知的重要程度过低，暂时无法使用实时更新。");
        else if(Build.VERSION.SDK_INT>=36)report.append("未检测到 Android 实时更新。传音时下拉通知栏可静音或断开连接。");
        else report.append("当前使用普通通知。传音时下拉通知栏可静音或断开连接。");
        statusReport.setText(report);
    }

    private void openNotificationSettings(){
        TopStatus s=relay==null?null:relay.status;
        if(s!=null && s.notifications && Build.VERSION.SDK_INT>=36 &&
                s.mode==TopStatus.Mode.STANDARD && s.promotion==TopStatus.Promotion.DISABLED){
            try{
                startActivity(new Intent(Settings.ACTION_APP_NOTIFICATION_PROMOTION_SETTINGS)
                    .putExtra(Settings.EXTRA_APP_PACKAGE,getPackageName()));
                return;
            }catch(ActivityNotFoundException | SecurityException ignored){}
        }
        try{
            startActivity(new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                .putExtra(Settings.EXTRA_APP_PACKAGE,getPackageName()));
        }catch(ActivityNotFoundException | SecurityException ignored){
            Toast.makeText(this,"请在系统设置中打开随声麦的通知管理。",Toast.LENGTH_LONG).show();
        }
    }

    @Override protected void onStop(){
        blackout(false);
        if(relay!=null){
            autoListen=relay.state==PREPARING || relay.state==LISTENING || relay.state==PAIRING;
            relay.detach(this);
            relay=null;
        }
        if(bound){unbindService(this);bound=false;}
        super.onStop();
    }

    private boolean connected(){return relay!=null && (relay.state==LIVE || relay.state==STANDBY || relay.state==MUTED || relay.state==RECONNECTING);}

    private void updateScreenTimeout(){
        // Leave the screen on during pairing and while the double-tap curtain is visible.
        boolean keep=dark || (relay!=null && relay.state!=IDLE && (!relay.smart || !connected()));
        if(keep)getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    }

    @Override public void peak(int value){meter.peak(value);}

    private void screen(String heading,String help,String caption){
        if(!connected())blackout(false);
        updateMode();
        updateScreenTimeout();
        boolean active=relay!=null && relay.state!=IDLE;
        forget.setVisibility(relay!=null && relay.hasTrust()?View.VISIBLE:View.GONE);
        title.setText(heading);
        hint.setText(help);
        act.setText(caption);
        act.setVisibility(caption.isEmpty()?View.GONE:View.VISIBLE);
        end.setVisibility(active?View.VISIBLE:View.GONE);
        dimButton.setVisibility(connected()?View.VISIBLE:View.GONE);
        meter.peak(-1);
        meterText.setText(!connected() || relay.state==STANDBY || relay.state==RECONNECTING?"麦克风关闭":relay.state==LIVE?"实时音量":"已静音");
        if(!connected())footer.setText(relay!=null && relay.smart?
            "确认配对后，锁屏时也能按需开麦":"开启麦克风后，切换应用或锁屏仍会传音");
        else if(relay.status!=null && !relay.status.notifications)footer.setText("允许通知后，可在通知栏查看和断开连接");
        else footer.setText(relay.state==LIVE?"可在通知栏静音或断开连接":"可在通知栏返回或断开连接");
    }

    @Override public void render(){
        updateStatusReport();
        address.setText(relay.address);
        code.setText(relay.code);
        relay.setMetering(!dark);
        switch(relay.state){
            case PREPARING: screen("准备连接","请将手机与电脑连接到同一局域网。","");break;
            case LISTENING: screen("连接电脑","在电脑端连接这台手机。若未自动发现，可手动输入上方地址。","");break;
            case PAIRING:
                if(relay.code.startsWith("已验证"))screen("已配对","请允许使用麦克风以恢复连接。","允许麦克风");
                else screen("核对配对码",relay.remembering()?"确认三组字符一致后，将记住这台电脑。以后打开随声麦可自动连接。":"请核对电脑显示的三组字符。完全一致才可开启麦克风。","配对码一致，开启麦克风");
                break;
            case WAITING: screen("等待电脑确认","请在电脑端核对配对码，点「确认接收」。","");break;
            case LIVE: screen("正在传音",relay.smart?
                "电脑正在使用麦克风。\n电脑停止使用后，手机会自动待机。":
                "切换应用或锁屏后仍会传音。\n点「静音」可暂停收音。","静音");break;
            case STANDBY: screen("智能待机",relay.message,"静音");break;
            case RECONNECTING: screen("正在自动重连",relay.retryMessage(),relay.isMuted()?"":"静音");break;
            case MUTED: screen("已静音",relay.message,"恢复传音");break;
            case IDLE: screen("麦克风已关闭",relay.message,"重新连接");break;
        }
    }

    private void action(){
        if(relay==null)return;
        if(relay.state==IDLE){relay.listen();return;}
        if(relay.state==LIVE || relay.state==STANDBY || relay.state==RECONNECTING){relay.mute();return;}
        if(relay.state!=PAIRING && relay.state!=MUTED)return;
        boolean needMic=checkSelfPermission(Manifest.permission.RECORD_AUDIO)!=PackageManager.PERMISSION_GRANTED;
        boolean askNotifications=Build.VERSION.SDK_INT>=33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED &&
            !getPreferences(MODE_PRIVATE).getBoolean("askedNotifications",false);
        if(needMic || askNotifications){
            java.util.ArrayList<String> permissions=new java.util.ArrayList<>();
            if(needMic)permissions.add(Manifest.permission.RECORD_AUDIO);
            if(askNotifications){
                getPreferences(MODE_PRIVATE).edit().putBoolean("askedNotifications",true).apply();
                permissions.add(Manifest.permission.POST_NOTIFICATIONS);
            }
            permissionSession=relay.sessionId;
            requestPermissions(permissions.toArray(new String[0]),PERMISSIONS);
            return;
        }
        if(relay.state==PAIRING)relay.approve();
        else relay.resumeAudio();
    }

    @Override public void onRequestPermissionsResult(int rc,String[] names,int[] grants){
        super.onRequestPermissionsResult(rc,names,grants);
        if(rc!=PERMISSIONS || relay==null || relay.sessionId!=permissionSession)return;
        permissionSession=0;
        if(relay.state!=PAIRING && relay.state!=MUTED)return;
        if(checkSelfPermission(Manifest.permission.RECORD_AUDIO)==PackageManager.PERMISSION_GRANTED)action();
        else hint.setText("需要麦克风权限。请到系统设置 → 应用 → 随声麦 → 权限中允许使用麦克风。");
    }
}
