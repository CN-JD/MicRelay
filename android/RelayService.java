package local.mic.relay;

import android.Manifest;
import android.app.*;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.graphics.drawable.Icon;
import android.media.*;
import android.net.*;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.util.Base64;
import android.os.Binder;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.security.keystore.*;
import java.io.*;
import java.security.*;
import java.security.spec.ECGenParameterSpec;
import java.net.*;
import java.util.*;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import javax.net.ssl.*;
import org.json.JSONException;

import static local.mic.relay.RelayService.State.*;

/** The activity binds while visible. Only a user-approved session starts the service. */
public final class RelayService extends Service {
    enum State { IDLE, PREPARING, LISTENING, PAIRING, WAITING, LIVE, STANDBY, MUTED, RECONNECTING }
    interface Listener {
        void render();
        void peak(int value);
    }
    final class LocalBinder extends Binder {
        RelayService service(){return RelayService.this;}
    }

    private static final int NOTICE=1;
    private static final String STOP="local.mic.relay.STOP", MUTE="local.mic.relay.MUTE";
    private final Handler main=new Handler(Looper.getMainLooper());
    private final LocalBinder binder=new LocalBinder();
    private Session session;
    private Listener listener;
    private boolean foreground;
    private volatile boolean metering;
    private final ExecutorService checks=Executors.newSingleThreadExecutor();
    private int checkId;
    private long islandUntil;
    private final Runnable expireIsland=this::updateNotice;
    TopStatus status;

    // All state and UI transitions are serialized on the main thread.
    State state=IDLE;
    boolean smart;
    String address="—", code="未连接", message="连接已结束。点击下方按钮重新连接。";
    long sessionId;

    @Override public void onCreate(){
        super.onCreate();
        smart=getSharedPreferences("relay",MODE_PRIVATE).getBoolean("smart",true);
    }
    @Override public IBinder onBind(Intent intent){return binder;}

    void setSmart(boolean enabled){
        smart=enabled;
        getSharedPreferences("relay",MODE_PRIVATE).edit().putBoolean("smart",enabled).apply();
        if(session!=null)session.policy.setSmart(enabled);
        if(listener!=null)listener.render();
    }

    void attach(Listener ui,boolean autoListen){
        listener=ui;
        if(state==LIVE)session.checkInputAfterSwitch();
        if(state==IDLE && autoListen)listen();
        else listener.render();
        refreshStatus();
    }

    void detach(Listener ui){
        if(listener!=ui)return;
        listener=null;
        metering=false;
        if(state==LIVE)session.checkInputAfterSwitch();
        // Do not leave a listening socket or unapproved pairing in the background.
        if(session!=null && !foreground)disconnect();
    }

    void setMetering(boolean enabled){metering=enabled && listener!=null;}

    boolean islandExpired(){return islandUntil>0 && SystemClock.elapsedRealtime()>=islandUntil;}

    void refreshStatus(){
        int id=++checkId;
        checks.execute(()->{
            TopStatus result=TopStatus.query(getApplicationContext());
            main.post(()->{
                if(checkId!=id)return;
                TopStatus.Mode old=status==null ? TopStatus.Mode.STANDARD : status.mode;
                status=result;
                if(foreground && state!=WAITING && result.mode!=old)updateNotice();
                if(listener!=null)listener.render();
            });
        });
    }

    private void show(State next){
        if(state==WAITING && (next==LIVE || next==STANDBY || next==MUTED)){
            // Switching apps or muting must not restart Xiaomi's 12-hour window.
            islandUntil=SystemClock.elapsedRealtime()+TopStatus.ISLAND_LIMIT_MS;
        }
        state=next;
        if(foreground)updateNotice();
        if(listener!=null)listener.render();
    }

    private void updateNotice(){
        main.removeCallbacks(expireIsland);
        if(!foreground)return;
        long remaining=islandUntil-SystemClock.elapsedRealtime();
        if(status!=null && status.mode==TopStatus.Mode.XIAOMI && remaining>=1000)
            main.postDelayed(expireIsland,remaining);
        NotificationManager manager=getSystemService(NotificationManager.class);
        try{
            manager.notify(NOTICE,notification(status,remaining));
        }catch(RuntimeException | LinkageError error){
            // A vendor extension must never interrupt the live audio connection.
            android.util.Log.w("MicRelay","Using standard notification",error);
            try{manager.notify(NOTICE,notification(null,0));}
            catch(RuntimeException ignored){ /* Channel or notifications disabled. */ }
        }
    }

    boolean hasTrust(){return getSharedPreferences("relay",MODE_PRIVATE).contains("trusted");}
    void forget(){
        getSharedPreferences("relay",MODE_PRIVATE).edit().remove("trusted").remove("muted").apply();
        if(session!=null)disconnect();
        if(listener!=null)listener.render();
    }
    boolean remembering(){return session!=null && session.modern;}
    void listen(){
        if(session!=null || listener==null)return;
        sessionId=SystemClock.elapsedRealtimeNanos();
        session=new Session();
        address="—";
        code="正在获取地址";
        show(PREPARING);
        session.start();
    }

    void approve(){
        if(session==null || state!=PAIRING || listener==null)return;
        if(checkSelfPermission(Manifest.permission.RECORD_AUDIO)!=PackageManager.PERMISSION_GRANTED)return;
        // Already bound and visible, promote synchronously before allowing any capture.
        // When the UI unbinds the started service continues to own this same socket.
        try{
            getSystemService(NotificationManager.class).createNotificationChannel(
                new NotificationChannel(TopStatus.CHANNEL,"麦克风连接",NotificationManager.IMPORTANCE_LOW));
            startService(new Intent(this,RelayService.class));
            state=WAITING;
            Notification n=notification(null,0);
            if(Build.VERSION.SDK_INT>=30)startForeground(NOTICE,n,ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
            else startForeground(NOTICE,n);
            foreground=true;
            session.setAwake(true);
        }catch(RuntimeException e){
            android.util.Log.w("MicRelay","Cannot start microphone service",e);
            finish("无法保持后台传音，请检查麦克风权限后在前台重新连接。");
            return;
        }
        listener.render();
        synchronized(session){session.approved=true;session.notifyAll();}
        refreshStatus();
    }

    boolean isMuted(){return session!=null && session.policy.plan().muted;}
    String retryMessage(){
        return isMuted()?"连接恢复后仍保持静音。":"麦克风已关闭。在原网络恢复连接后将按当前模式工作。";
    }

    void mute(){
        if(session==null || (state!=LIVE && state!=STANDBY && state!=RECONNECTING))return;
        session.policy.mute(true);
        if(hasTrust())getSharedPreferences("relay",MODE_PRIVATE).edit().putBoolean("muted",true).apply();
        message="已暂停收音。切换应用或锁屏也会保持静音。";
        show(state==RECONNECTING?RECONNECTING:MUTED);
    }

    void resumeAudio(){
        if(session==null || state!=MUTED || listener==null)return;
        if(checkSelfPermission(Manifest.permission.RECORD_AUDIO)!=PackageManager.PERMISSION_GRANTED)return;
        session.policy.mute(false);
        getSharedPreferences("relay",MODE_PRIVATE).edit().remove("muted").apply();
        // Only the recording thread publishes LIVE after startRecording succeeds.
        if(smart){
            message="正在检查电脑是否使用麦克风…";
            show(STANDBY);
        }
    }

    void disconnect(){finish("已断开。点击下方按钮重新连接。");}

    private void finish(String reason){
        release();
        stopSelf();
        code="未连接";
        message=reason;
        show(IDLE);
    }

    private void release(){
        main.removeCallbacks(expireIsland);
        islandUntil=0;
        if(session!=null){session.cancel();session=null;}
        if(foreground)stopForeground(STOP_FOREGROUND_REMOVE);
        foreground=false;
    }

    @Override public void onDestroy(){
        listener=null;
        ++checkId;
        checks.shutdownNow();
        release();
        super.onDestroy();
    }

    @Override public int onStartCommand(Intent intent,int flags,int id){
        if(!foreground){
            stopSelf(id);
        }else if(intent!=null && intent.getLongExtra("session",0)==sessionId){
            if(STOP.equals(intent.getAction()))disconnect();
            else if(MUTE.equals(intent.getAction()))mute();
        }
        // Never recreate an authorized microphone session after process death.
        return START_NOT_STICKY;
    }

    private PendingIntent control(String action){
        Intent command=new Intent(this,RelayService.class).setAction(action).putExtra("session",sessionId);
        return PendingIntent.getService(this,(int)sessionId,command,PendingIntent.FLAG_IMMUTABLE);
    }

    private Notification notification(TopStatus capabilities,long remaining){
        boolean muted=isMuted(), standby=state==STANDBY, retry=state==RECONNECTING;
        Intent open=new Intent(this,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP|Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent returnToApp=PendingIntent.getActivity(this,0,open,PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder b=new Notification.Builder(this,TopStatus.CHANNEL)
            .setSmallIcon(muted || standby || retry?R.drawable.ic_muted:R.drawable.ic_wave)
            .setOngoing(true).setOnlyAlertOnce(true).setShowWhen(false)
            .setContentIntent(returnToApp)
            .setContentTitle(state==WAITING?"等待电脑确认":retry?"正在自动重连":standby?"智能待机，麦克风已关闭":TopStatus.title(muted))
            .setContentText(state==WAITING?"点按返回随声麦":retry?retryMessage():standby?message:TopStatus.detail(muted))
            .setCategory(Notification.CATEGORY_SERVICE);
        if(Build.VERSION.SDK_INT>=31)b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        Notification.Action end=new Notification.Action.Builder(
            Icon.createWithResource(this,android.R.drawable.ic_menu_close_clear_cancel),"断开连接",control(STOP)).build();
        if(state==LIVE || standby || muted || retry){
            // Restoring audio always requires a deliberate action in the foreground.
            Notification.Action primary=muted
                ? new Notification.Action.Builder(Icon.createWithResource(this,R.drawable.ic_wave),"返回应用",returnToApp).build()
                : new Notification.Action.Builder(Icon.createWithResource(this,R.drawable.ic_muted),"静音",control(MUTE)).build();
            b.addAction(primary);
            // The vendor templates have only live and explicitly muted states.
            if(capabilities!=null && !standby && !retry){
                try{capabilities.apply(this,b,muted,primary,end,remaining);}
                catch(JSONException ignored){ /* Keep the native controls. */ }
            }
        }
        b.addAction(end);
        return b.build();
    }

    private InetAddress wifi(){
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
    private final class Session extends Thread {
        volatile boolean approved,closed;
        final StreamPolicy policy=new StreamPolicy(smart);
        private final PowerManager.WakeLock wake=getSystemService(PowerManager.class)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK,"MicRelay:stream");
        synchronized void setAwake(boolean needed){
            if(needed && !closed){
                if(!wake.isHeld())wake.acquire();
            }else if(wake.isHeld())wake.release();
        }
        private volatile long checkInputUntil;
        private long lastReopen=-10000;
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
        void ui(Runnable r){main.post(()->{if(session==this&&!closed)r.run();});}
        void checkInputAfterSwitch(){checkInputUntil=SystemClock.elapsedRealtime()+8000;}
        private static final int PAIR=0x524d3031, RESUME=0x524d5232; // RM01, RMR2
        private static final long RETRY_MS=30*60*1000L;
        private byte[] ticket; // Only for this confirmed session, never persisted.
        private int frameMs=20;
        private boolean opus;
        private volatile boolean peerEnded, modern;
        private static final int TRUST=0x524d5437; // RMT7
        private int mediaPort,generation;
        private volatile MediaSender sender;
        private NsdManager.RegistrationListener registration;

        private void publish(){
            if(registration!=null)return;
            try{
                byte[] hash=MessageDigest.getInstance("SHA-256").digest(cert);
                StringBuilder name=new StringBuilder("MicRelay-");
                for(int i=0;i<8;i++)name.append(String.format(Locale.ROOT,"%02x",hash[i]&255));
                NsdServiceInfo info=new NsdServiceInfo();
                info.setServiceName(name.toString());
                info.setServiceType("_micrelay._tcp.");
                info.setPort(42861);
                registration=new NsdManager.RegistrationListener(){
                    public void onServiceRegistered(NsdServiceInfo s){}
                    public void onServiceUnregistered(NsdServiceInfo s){}
                    public void onRegistrationFailed(NsdServiceInfo s,int reason){}
                    public void onUnregistrationFailed(NsdServiceInfo s,int reason){}
                };
                getSystemService(NsdManager.class).registerService(info,NsdManager.PROTOCOL_DNS_SD,registration);
            }catch(Exception ignored){registration=null;}
        }
        private void unpublish(){
            if(registration!=null)try{
                getSystemService(NsdManager.class).unregisterService(registration);
            }catch(RuntimeException ignored){}
            registration=null;
        }

        void cancel(){
            closed=true;
            setAwake(false);
            interrupt();
            // Give the single writer time to send the explicit end marker. Also
            // unblock accept, TLS and any stalled write without blocking the UI.
            new Thread(()->{
                try{Session.this.join(350);}catch(InterruptedException ignored){}
                close(server);
                close(sock);
            },"MicRelay-close").start();
        }
        private void close(Closeable value){
            if(value!=null)try{value.close();}catch(IOException ignored){}
        }

        public void run(){
            String failure="无法准备连接，请检查 Wi-Fi 后重试。";
            try{
                InetAddress ip=wifi();
                if(ip==null){failure="未找到局域网地址。请先连上与电脑相同的 Wi-Fi。";return;}
                failure="无法建立加密服务，请重新连接或查看系统网络权限。";
                SSLContext tls=context();
                failure="连接已中断。请检查两台设备是否在同一个局域网。";
                long deadline=0;
                while(!closed){
                    try{
                        if(deadline!=0){
                            InetAddress currentIp=wifi();
                            if(currentIp==null){
                                unpublish();
                                if(SystemClock.elapsedRealtime()>=deadline)return;
                                Thread.sleep(3000);continue;
                            }
                            if(!currentIp.equals(ip))unpublish();
                            ip=currentIp;
                            ui(()->address=currentIp.getHostAddress());
                        }
                        if(!accept(tls,ip,deadline)){
                            failure=deadline==0?"电脑已断开或确认超时，请重新连接。":"自动重连已超时，请重新配对。";
                            return;
                        }
                        if(closed)return;
                        deadline=0;
                        unpublish();
                        android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);
                        transmit(sock);
                    }catch(IOException e){
                        if(ticket==null)throw e;
                        setAwake(false);
                        // The original Wi-Fi interface may still be unavailable.
                        if(deadline!=0 && !closed)Thread.sleep(2000);
                    }finally{
                        close(server);
                        SSLSocket current=sock;
                        lost(current,false);
                        close(current);
                        setAwake(false);
                    }
                    if(peerEnded || ticket==null){
                        failure="电脑已断开，请重新连接。";
                        return;
                    }
                    if(!closed && deadline==0){
                        deadline=SystemClock.elapsedRealtime()+RETRY_MS;
                        ui(()->show(RECONNECTING));
                    }
                }
            }catch(Exception e){
                if(!closed)android.util.Log.w("MicRelay",e.toString());
            }finally{
                unpublish();
                if(ticket!=null)Arrays.fill(ticket,(byte)0);
                setAwake(false);
                final String msg=failure;
                ui(()->finish(msg));
            }
        }

        // Only listen on a private Wi-Fi address while waiting for a client.
        // A failed recovery attempt must not replace the approved pairing or
        // extend the time during which the ticket can be used.
        private boolean accept(SSLContext tls,InetAddress ip,long deadline) throws Exception {
            boolean retry=deadline!=0;
            if(retry && SystemClock.elapsedRealtime()>=deadline)return false;
            server=(SSLServerSocket)tls.getServerSocketFactory().createServerSocket();
            server.setReuseAddress(true);
            server.bind(new InetSocketAddress(ip,42861),1);
            publish();
            if(!retry)ui(()->{
                address=ip.getHostAddress();
                code="等待电脑连接";
                show(LISTENING);
            });
            while(!closed){
                if(retry){
                    long left=deadline-SystemClock.elapsedRealtime();
                    if(left<=0)return false;
                    server.setSoTimeout((int)Math.min(left,15000));
                }
                try{sock=(SSLSocket)server.accept();}catch(SocketTimeoutException timeout){
                    if(!ip.equals(wifi())){unpublish();throw new IOException("Wi-Fi changed");}
                    continue;
                }
                if(closed)return false;
                sock.setTcpNoDelay(true);
                sock.setSoTimeout(6500);
                sock.setEnabledProtocols(new String[]{"TLSv1.2"});
                try{sock.startHandshake();}catch(IOException failed){close(sock);sock=null;continue;}
                DataInputStream in=new DataInputStream(sock.getInputStream());
                OutputStream out=sock.getOutputStream();
                int magic;
                try{magic=in.readInt();}catch(IOException failed){close(sock);sock=null;continue;}
                if(!retry && magic==TRUST){
                    byte[] presented=new byte[32];
                    in.readFully(presented);
                    String pinned=getSharedPreferences("relay",MODE_PRIVATE).getString("trusted","");
                    byte[] expected=Base64.decode(pinned,Base64.NO_WRAP);
                    boolean match=MessageDigest.isEqual(expected,MessageDigest.getInstance("SHA-256").digest(presented));
                    Arrays.fill(presented,(byte)0);
                    if(!match){
                        out.write(10);
                        try{magic=in.readInt();}catch(IOException end){close(sock);sock=null;continue;}
                    }else{
                        out.write(9);
                        int mode=in.read();
                        if(mode!='U' && mode!='C')throw new IOException("Invalid trusted mode");
                        modern=true;
                        policy.enableMonitor();
                        if(getSharedPreferences("relay",MODE_PRIVATE).getBoolean("muted",false))policy.mute(true);
                        server.close();
                        ui(()->{
                            if(listener==null)return;
                            code="已验证受信任的电脑";
                            show(PAIRING);
                            if(checkSelfPermission(Manifest.permission.RECORD_AUDIO)==PackageManager.PERMISSION_GRANTED)
                                approve();
                        });
                        return complete(in,out,mode,true);
                    }
                }
                if(!retry && magic==PAIR){
                    server.close();
                    return pair(in,out);
                }
                if(magic==RESUME){
                    byte[] presented=new byte[32];
                    in.readFully(presented);
                    boolean match=retry && MessageDigest.isEqual(ticket,presented);
                    Arrays.fill(presented,(byte)0);
                    if(match && SystemClock.elapsedRealtime()<deadline){
                        server.close();
                        out.write(9);
                        if(in.read()!='A')throw new IOException();
                        if(modern && frameMs==10)mediaPort=in.readUnsignedShort();
                        return SystemClock.elapsedRealtime()<deadline;
                    }
                    // A previous session's client must stop retrying. Do not
                    // interrupt the current listener or begin a new pairing.
                    out.write(10);
                }
                close(sock);
                sock=null;
            }
            return false;
        }

        private boolean pair(DataInputStream in,OutputStream out) throws Exception {
            byte[] client=new byte[16],phone=new byte[16];
            in.readFully(client);
            SecureRandom random=new SecureRandom();
            random.nextBytes(phone);
            // An old receiver still sees MRA2. A new receiver also recognizes
            // MRA3 and can request shorter frames during confirmation.
            boolean fast=false;
            if(client[0]=='M' && client[1]=='R' && client[2]=='S' && client[3]=='1'){
                policy.enableMonitor();
                fast=client[4]=='F' && client[5]=='1' && client[6]=='0';
                phone[0]='M';phone[1]='R';phone[2]='A';phone[3]=(byte)(fast?'3':'2');
                modern=fast && client[7]=='U' && client[8]=='1' && client[9]=='7';
                if(modern){phone[4]='U';phone[5]='1';phone[6]='7';}
            }
            out.write(phone);
            MessageDigest hash=MessageDigest.getInstance("SHA-256");hash.update(cert);hash.update(client);
            byte[] h=hash.digest(phone);
            String match=String.format(Locale.US,"%02X%02X  %02X%02X  %02X%02X",h[0],h[1],h[2],h[3],h[4],h[5]);
            ui(()->{code=match;show(PAIRING);});
            sock.setSoTimeout(120000);
            int ack=in.read();
            if(!fast && (ack=='F' || ack=='O'))return false;
            return complete(in,out,ack,false);
        }

        private boolean complete(DataInputStream in,OutputStream out,int ack,boolean trusted) throws Exception {
            modern=modern && (ack=='U' || ack=='C');
            if(ack=='F' || ack=='O' || (modern && ack=='U')){
                frameMs=10;
                opus=ack=='O';
            }
            boolean resumable=(ack=='R' || modern || frameMs==10) && policy.plan().compatible;
            if(!resumable && ack!='Y')return false;
            for(int i=0;!approved&&!closed&&i<450;i++){
                out.write(0);
                synchronized(this){if(!approved && !closed)wait(250);}
            }
            if(!approved || closed)return false;
            if(resumable){
                SecureRandom random=new SecureRandom();
                byte[] key=new byte[32],credential=null;
                random.nextBytes(key);
                out.write(8);out.write(key);
                if(modern && !trusted){
                    credential=new byte[32];
                    random.nextBytes(credential);
                    out.write(credential);
                }
                sock.setSoTimeout(6500);
                if(in.read()!='A')return false;
                if(modern && frameMs==10)mediaPort=in.readUnsignedShort();
                if(credential!=null){
                    String hash=Base64.encodeToString(MessageDigest.getInstance("SHA-256").digest(credential),Base64.NO_WRAP);
                    Arrays.fill(credential,(byte)0);
                    ui(()->{
                        getSharedPreferences("relay",MODE_PRIVATE).edit().putString("trusted",hash).remove("muted").apply();
                        if(listener!=null)listener.render();
                    });
                }
                ticket=key;
            }
            return true;
        }

        // The reader can fail while the writer is asleep or blocked on audio.
        // Invalidate its plan and wake it. A delayed old reader has no authority
        // over a replacement socket.
        private void lost(SSLSocket link,boolean explicit){
            synchronized(policy){
                if(link==null || sock!=link)return;
                peerEnded=explicit;
                sock=null;
                policy.transportLost();
            }
        }

        private void readControls(SSLSocket link,DataInputStream in,boolean resumable){
            boolean explicit=false;
            try{
                int timeout=0;
                while(!closed && sock==link){
                    int next=policy.plan().record()?5500:resumable?120000:12000;
                    if(timeout!=next){link.setSoTimeout(next);timeout=next;}
                    int control;
                    try{control=in.read();}
                    catch(SocketTimeoutException e){
                        // The screen can go off during the last live read.
                        if(timeout==5500 && !policy.plan().record())continue;
                        throw e;
                    }
                    if(control=='X' && resumable){explicit=true;break;}
                    if(modern && (control=='U' || control=='B')){
                        int id=in.readInt();
                        MediaSender current=sender;
                        if(current!=null && sock==link)current.control(id,control=='U');
                        continue;
                    }
                    if(control=='K'){
                        synchronized(policy){
                            if(sock==link && !policy.plan().record())policy.notifyAll();
                        }
                        continue;
                    }
                    if(control!='D' || !policy.plan().compatible)break;
                    int epoch=in.readUnsignedByte(), demand=in.readUnsignedByte();
                    if(demand>StreamPolicy.UNSUPPORTED)break;
                    synchronized(policy){
                        if(sock==link)policy.demand(epoch,demand);
                    }
                }
            }catch(IOException ignored){}
            finally{
                // On a local stop the writer owns the final end marker.
                if(!closed){
                    lost(link,explicit);
                    close(link);
                }
            }
        }

        private void transmit(SSLSocket link) throws IOException,InterruptedException {
            DataInputStream in=new DataInputStream(link.getInputStream());
            OutputStream out=link.getOutputStream();
            boolean resumable=ticket!=null;
            new Thread(()->readControls(link,in,resumable),"MicRelay-heartbeat").start();
            try{
                byte[] frame=new byte[1+32*frameMs];
                frame[0]=(byte)(frameMs==10?11:1);
                int monitoring=-1;
                StreamPolicy.Plan announced=null;
                while(!closed){
                    StreamPolicy.Plan p=policy.plan();
                    if(sock!=link)break;
                    int request=p.monitor()?p.epoch:-1;
                    if(request!=monitoring){
                        if(request>=0)out.write(new byte[]{5,(byte)request});
                        else out.write(6);
                        monitoring=request;
                    }
                    if(!p.record()){
                        // Legacy peers know only the mute marker; never silently fall
                        // back to continuous recording if the user selected smart mode.
                        out.write(p.muted || !p.compatible?2:p.demand==StreamPolicy.UNSUPPORTED?7:3);
                        setAwake(false);
                        if(p!=announced){
                            if(p.muted)ui(()->{if(policy.plan()==p && (state==RECONNECTING || state==WAITING)){message="已暂停收音。点「恢复传音」可重新启用。";show(MUTED);}});
                            else standby(p);
                        }
                        announced=p;
                        policy.pause(p,modern?90000:ticket!=null?45000:p.compatible?4000:1000);
                        continue;
                    }
                    announced=null;
                    setAwake(true);
                    try{
                        stream(out,frame,p);
                        // Give the audio driver time to close the old input before
                        // opening a replacement. The TLS connection stays open.
                        if(!closed)policy.pause(p,600);
                    }catch(IllegalStateException | IllegalArgumentException | SecurityException e){
                        // An audio input may become unavailable while another app uses it.
                        // Keep the paired TCP session alive without transmitting audio.
                        android.util.Log.w("MicRelay","Audio input unavailable",e);
                        synchronized(policy){
                            if(policy.plan()!=p)continue;
                            policy.mute(true);
                        }
                        ui(()->{
                            if(!policy.plan().muted)return;
                            message="暂时无法使用麦克风。结束其他通话或录音后，点「恢复传音」。";
                            show(MUTED);
                        });
                    }
                }
            }finally{
                // Only the sender writes to this stream, including during cancel.
                if(closed && resumable)try{out.write(10);}catch(IOException ignored){}
            }
        }

        private void standby(StreamPolicy.Plan p){
            ui(()->{
                if(policy.plan()!=p)return;
                if(!p.compatible)message="电脑端版本过旧。请更新接收器，或切换到持续传音。";
                else if(p.demand==StreamPolicy.UNSUPPORTED)message="无法检测电脑录音状态。请检查 VB-CABLE，或切换到持续传音。";
                else if(p.demand==StreamPolicy.UNKNOWN)message="正在检查电脑是否使用麦克风…";
                else message="电脑使用 CABLE Output 时会自动开麦。\n点「静音」可禁止自动开麦。";
                show(STANDBY);
            });
        }

        // Some audio drivers keep returning successful reads filled with zeros
        // after a screen/app switch. Only reopen a previously working input once
        // in that window. Never try to undo a user mute or Android's audio policy.
        private boolean reopenAllowed(AudioRecord mic){
            long now=SystemClock.elapsedRealtime();
            if(closed || !policy.plan().record() || now-lastReopen<10000)return false;
            if(getSystemService(AudioManager.class).isMicrophoneMute())return false;
            if(Build.VERSION.SDK_INT>=29){
                AudioRecordingConfiguration config=mic.getActiveRecordingConfiguration();
                if(config!=null && config.isClientSilenced())return false;
            }
            lastReopen=now;
            checkInputUntil=0;
            return true;
        }

        private boolean hasSignal(byte[] frame){
            for(int i=1;i<frame.length;i++)if(frame[i]!=0)return true;
            return false;
        }

        private void stream(OutputStream out,byte[] frame,StreamPolicy.Plan p) throws IOException {
            QuietGate gate=p.smart?new QuietGate(frameMs):null;
            int min=AudioRecord.getMinBufferSize(16000,AudioFormat.CHANNEL_IN_MONO,AudioFormat.ENCODING_PCM_16BIT);
            AudioRecord mic=new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION,16000,
                AudioFormat.CHANNEL_IN_MONO,AudioFormat.ENCODING_PCM_16BIT,Math.max(min,3840));
            OpusWriter encoder=null;
            MediaSender media=null;
            try{
                if(closed || policy.plan()!=p)return;
                if(opus){
                    encoder=new OpusWriter(out);
                    out=encoder;
                }
                if(closed || policy.plan()!=p)return;
                mic.startRecording();
                if(mic.getRecordingState()!=AudioRecord.RECORDSTATE_RECORDING)throw new IllegalStateException();
                SSLSocket active=sock;
                if(active==null || policy.plan()!=p)return;
                if(modern && frameMs==10 && mediaPort!=0){
                    media=new MediaSender(out,active.getLocalAddress(),active.getInetAddress(),mediaPort,++generation);
                    sender=media;
                    out=media;
                }
                ui(()->{if(policy.plan()==p && state!=LIVE)show(LIVE);});
                int ticks=0, silentFrames=0;
                boolean hadSignal=false;
                while(!closed && policy.plan()==p){
                    int pos=1;
                    while(pos<frame.length && !closed && policy.plan()==p){
                        int got=mic.read(frame,pos,frame.length-pos,AudioRecord.READ_BLOCKING);
                        if(got==AudioRecord.ERROR_DEAD_OBJECT && reopenAllowed(mic))return;
                        if(got<=0)throw new IllegalStateException("AudioRecord.read: "+got);
                        pos+=got;
                    }
                    if(closed || policy.plan()!=p)break;
                    if(media!=null)media.tick();
                    if(gate==null)out.write(frame);
                    else gate.write(frame,out);
                    boolean checking=checkInputUntil>SystemClock.elapsedRealtime();
                    if((!hadSignal || checking) && hasSignal(frame)){
                        hadSignal=true;
                        silentFrames=0;
                    }else if(hadSignal && checking){
                        // Only recover after 1.5 s of entirely blank input.
                        if(++silentFrames%(1500/frameMs)==0 && reopenAllowed(mic))return;
                    }else silentFrames=0;
                    if(metering && ++ticks%(80/frameMs)==0){
                        int peak=0;
                        for(int i=1;i<frame.length;i+=2)peak=Math.max(peak,Math.abs((frame[i]&255)|(frame[i+1]<<8)));
                        final int value=peak;
                        ui(()->{if(listener!=null && state==LIVE && metering)listener.peak(value);});
                    }
                }
            }finally{
                sender=null;
                if(media!=null)media.close();
                mic.release();
                if(encoder!=null)encoder.close();
                if(gate!=null)gate.reset();
                Arrays.fill(frame,1,frame.length,(byte)0);
            }
        }
    }
}
