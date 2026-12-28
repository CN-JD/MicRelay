package local.mic.relay;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.Context;
import android.content.pm.PackageManager;
import android.graphics.drawable.Icon;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** Capability checks and additions to the one existing microphone notification. */
final class TopStatus {
    enum Mode { STANDARD, LIVE_UPDATE, XIAOMI }
    enum Promotion { UNAVAILABLE, CHANNEL_MIN, DISABLED, ALLOWED }
    static final String CHANNEL="stream";
    static final long ISLAND_LIMIT_MS=12*60*60*1000L;
    private static final String PROMOTE="android.permission.POST_PROMOTED_NOTIFICATIONS";
    static final String APP_ID="com.xiaomi.xms.APP_ID";
    static final String BUSINESS="local.mic.relay.XIAOMI_BUSINESS";
    private static final String PARAM="miui.focus.param";
    private static final String PIC="miui.focus.pic_mic";
    private static final String APP="miui.focus.pic_app";
    private static final String PRIMARY="miui.focus.action_primary";
    private static final String END="miui.focus.action_end";

    final boolean xiaomi, notifications, focusAllowed;
    final Promotion promotion;
    final int protocol;
    final String business;
    final Mode mode;

    TopStatus(boolean xiaomi, int protocol, boolean notifications, boolean focusAllowed,
              String business, Promotion promotion){
        this.xiaomi=xiaomi;
        this.protocol=protocol;
        this.notifications=notifications;
        this.focusAllowed=focusAllowed;
        this.business=business;
        this.promotion=promotion;
        boolean island=xiaomi && protocol>=3 && focusAllowed && !business.isEmpty();
        mode=!notifications ? Mode.STANDARD : island ? Mode.XIAOMI :
            promotion==Promotion.ALLOWED ? Mode.LIVE_UPDATE : Mode.STANDARD;
    }

    static boolean isXiaomi(){
        return "Xiaomi".equalsIgnoreCase(Build.MANUFACTURER)
            || "Redmi".equalsIgnoreCase(Build.MANUFACTURER)
            || "POCO".equalsIgnoreCase(Build.MANUFACTURER)
            || "Xiaomi".equalsIgnoreCase(Build.BRAND)
            || "Redmi".equalsIgnoreCase(Build.BRAND)
            || "POCO".equalsIgnoreCase(Build.BRAND);
    }

    // SystemUI provider calls may block. Never run this on the UI or recording thread.
    static TopStatus query(Context context){
        NotificationManager manager=context.getSystemService(NotificationManager.class);
        boolean enabled=false, allowed=false;
        Promotion promotion=Promotion.UNAVAILABLE;
        boolean xiaomi=isXiaomi();
        int version=0;
        String scene="";
        try{
            NotificationChannel channel=manager.getNotificationChannel(CHANNEL);
            enabled=manager.areNotificationsEnabled() &&
                (channel==null || channel.getImportance()!=NotificationManager.IMPORTANCE_NONE);
            if(enabled && Build.VERSION.SDK_INT>=36){
                // Some early Android 16 systems expose the API without the permission or UI.
                boolean granted=manager.canPostPromotedNotifications();
                if(!granted)context.getPackageManager().getPermissionInfo(PROMOTE,0);
                promotion=channel!=null && channel.getImportance()==NotificationManager.IMPORTANCE_MIN
                    ? Promotion.CHANNEL_MIN : granted ? Promotion.ALLOWED : Promotion.DISABLED;
            }
        }catch(PackageManager.NameNotFoundException | RuntimeException | LinkageError ignored){
            // Keep ordinary notifications on systems without promotion support.
        }
        if(xiaomi){
            try{
                version=Settings.System.getInt(context.getContentResolver(),"notification_focus_protocol",0);
                Bundle info=context.getPackageManager()
                    .getApplicationInfo(context.getPackageName(),PackageManager.GET_META_DATA).metaData;
                if(info!=null && info.containsKey(APP_ID) && info.get(BUSINESS)!=null)
                    scene=info.get(BUSINESS).toString();
                if(enabled && version>=3 && !scene.isEmpty()){
                    Bundle request=new Bundle();
                    request.putString("package",context.getPackageName());
                    Bundle response=context.getContentResolver().call(
                        Uri.parse("content://miui.statusbar.notification.public"),"canShowFocus",null,request);
                    allowed=response!=null && response.getBoolean("canShowFocus",false);
                }
            }catch(PackageManager.NameNotFoundException | RuntimeException ignored){
                // Absent/disabled provider, unsupported system or unconfigured application.
            }
        }
        return new TopStatus(xiaomi,version,enabled,allowed,scene,promotion);
    }

    static String label(boolean muted){return muted?"已静音":"传音中";}
    static String title(boolean muted){return muted?"已静音，连接保持中":"正在向电脑传音";}
    static String detail(boolean muted){return muted?"回到随声麦后可手动恢复传音":"麦克风已开启，点按返回随声麦";}

    /** Xiaomi summary template 2, small icon and expanded template 17. */
    private static String islandJson(boolean muted,String scene,int seconds) throws JSONException {
        JSONObject icon=new JSONObject().put("type",1).put("pic",PIC);
        JSONObject left=new JSONObject().put("type",1).put("picInfo",icon);
        JSONObject right=new JSONObject().put("title",label(muted)).put("showHighlightColor",true);
        JSONObject island=new JSONObject()
            .put("islandProperty",2).put("islandOrder",false).put("islandTimeout",seconds)
            .put("highlightColor",muted?"#FFCA7A":"#85EBC5")
            .put("bigIslandArea",new JSONObject().put("imageTextInfoLeft",left).put("textInfo",right))
            .put("smallIslandArea",new JSONObject().put("picInfo",icon));
        JSONObject card=new JSONObject().put("title",title(muted)).put("content",detail(muted))
            .put("animIconInfo",new JSONObject().put("type",0).put("src",PIC).put("srcDark",PIC));
        JSONArray buttons=new JSONArray()
            .put(new JSONObject().put("action",PRIMARY).put("clickWithCollapse",muted))
            .put(new JSONObject().put("action",END).put("clickWithCollapse",true));
        JSONObject data=new JSONObject().put("protocol",1).put("business",scene)
            .put("updatable",true).put("filterWhenNoPermission",false)
            .put("islandFirstFloat",false).put("enableFloat",false)
            .put("aodTitle","随声麦 · "+label(muted)).put("aodPic",PIC)
            .put("param_island",island).put("iconTextInfo",card)
            .put("picInfo",new JSONObject().put("type",1).put("pic",APP).put("picDark",APP))
            .put("textButton",buttons);
        return new JSONObject().put("param_v2",data).toString();
    }

    void apply(Context context,Notification.Builder builder,boolean muted,
               Notification.Action primary,Notification.Action end,long remainingMs) throws JSONException {
        Bundle extra=new Bundle();
        if(mode==Mode.XIAOMI){
            if(remainingMs<1000)return;
            Bundle pics=new Bundle();
            pics.putParcelable(PIC,Icon.createWithResource(context,
                muted?R.drawable.status_muted:R.drawable.status_live));
            pics.putParcelable(APP,Icon.createWithResource(context,R.drawable.icon));
            Bundle actions=new Bundle();
            actions.putParcelable(PRIMARY,primary);
            actions.putParcelable(END,end);
            extra.putBundle("miui.focus.pics",pics);
            extra.putBundle("miui.focus.actions",actions);
            extra.putString(PARAM,islandJson(muted,business,(int)(remainingMs/1000)));
        }else if(mode==Mode.LIVE_UPDATE && Build.VERSION.SDK_INT>=36){
            // The public extra works across Android 16, including before the 36.1 setter.
            extra.putBoolean("android.requestPromotedOngoing",true);
            builder.setShortCriticalText(label(muted));
        }
        builder.addExtras(extra);
    }
}
