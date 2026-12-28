package local.mic.relay;

import android.app.Activity;
import android.app.Instrumentation;
import android.app.Notification;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.graphics.drawable.Icon;
import android.os.Build;
import android.os.Bundle;
import android.os.Parcel;
import android.util.Log;
import org.json.JSONArray;
import org.json.JSONObject;

import static local.mic.relay.TopStatus.Mode.*;
import static local.mic.relay.TopStatus.Promotion.*;

/** Standalone Android test package. No recording, networking or notification posting. */
public final class TopStatusTest extends Instrumentation {
    @Override public void onCreate(Bundle args) {
        super.onCreate(args);
        start();
    }

    private void check(boolean success, String message) {
        if (!success) throw new AssertionError(message);
    }

    private Notification roundTrip(TopStatus status, boolean muted) throws Exception {
        return roundTrip(status, muted, TopStatus.ISLAND_LIMIT_MS);
    }

    private Notification roundTrip(TopStatus status, boolean muted, long remainingMs) throws Exception {
        Context context = getTargetContext();
        Intent intent = new Intent(context, TopStatusTest.class);
        PendingIntent first = PendingIntent.getActivity(context, 10, intent, PendingIntent.FLAG_IMMUTABLE);
        PendingIntent second = PendingIntent.getService(context, 11, intent, PendingIntent.FLAG_IMMUTABLE);
        Icon icon = Icon.createWithResource(context, R.drawable.ic_wave);
        Notification.Action primary = new Notification.Action.Builder(icon, muted ? "返回应用" : "静音", first).build();
        Notification.Action end = new Notification.Action.Builder(icon, "断开连接", second).build();
        Notification.Builder builder = new Notification.Builder(context, TopStatus.CHANNEL)
            .setSmallIcon(R.drawable.ic_wave).setContentTitle(TopStatus.title(muted))
            .setOngoing(true).addAction(primary).addAction(end);
        status.apply(context, builder, muted, primary, end, remainingMs);
        Parcel data = Parcel.obtain();
        try {
            builder.build().writeToParcel(data, 0);
            data.setDataPosition(0);
            return Notification.CREATOR.createFromParcel(data);
        } finally {
            data.recycle();
        }
    }

    private void checkIsland(boolean muted) throws Exception {
        TopStatus status = new TopStatus(true, 3, true, true, "mic_test", ALLOWED);
        check(status.mode == XIAOMI, "Priority of Xiaomi when eligible");
        Notification n = roundTrip(status, muted, muted ? 20000 : TopStatus.ISLAND_LIMIT_MS);
        Bundle extras = n.extras;
        check(!extras.containsKey("android.requestPromotedOngoing"), "Duplicate request");
        JSONObject body = new JSONObject(extras.getString("miui.focus.param")).getJSONObject("param_v2");
        check("mic_test".equals(body.getString("business")), "Missing business");
        check(body.getBoolean("updatable") && !body.getBoolean("filterWhenNoPermission"), "Unsafe fallback");
        JSONObject island = body.getJSONObject("param_island");
        check(island.getInt("islandTimeout") == (muted ? 20 : 43200), "Expiration reset");
        JSONObject big = island.getJSONObject("bigIslandArea");
        check((muted ? "已静音" : "传音中").equals(big.getJSONObject("textInfo").getString("title")), "Wrong label");
        String mic = big.getJSONObject("imageTextInfoLeft").getJSONObject("picInfo").getString("pic");
        check(mic.equals(island.getJSONObject("smallIslandArea").getJSONObject("picInfo").getString("pic")), "Small icon");
        JSONObject card = body.getJSONObject("iconTextInfo");
        check(mic.equals(card.getJSONObject("animIconInfo").getString("src")), "Card icon");
        check(TopStatus.title(muted).equals(card.getString("title")), "Card title");
        Bundle pics = extras.getBundle("miui.focus.pics");
        Icon statusIcon = pics.getParcelable(mic);
        Icon appIcon = pics.getParcelable(body.getJSONObject("picInfo").getString("pic"));
        check(statusIcon.getResId() == (muted ? R.drawable.status_muted : R.drawable.status_live), "Wrong state icon");
        check(statusIcon.loadDrawable(getTargetContext()) != null && appIcon.loadDrawable(getTargetContext()) != null, "Missing resource");
        JSONArray buttons = body.getJSONArray("textButton");
        Bundle actions = extras.getBundle("miui.focus.actions");
        check(buttons.length() == 2 && actions.size() == 2, "Buttons");
        for (int i = 0; i < 2; i++) {
            Notification.Action action = actions.getParcelable(buttons.getJSONObject(i).getString("action"));
            check(n.actions[i].title.equals(action.title) && n.actions[i].actionIntent.equals(action.actionIntent), "Action mismatch");
        }
    }

    @Override public void onStart() {
        Bundle out = new Bundle();
        try {
            checkIsland(false);
            checkIsland(true);
            Notification expired = roundTrip(new TopStatus(true, 3, true, true, "mic_test", ALLOWED), false, 0);
            check(!expired.extras.containsKey("miui.focus.param") && expired.actions.length == 2, "Expired session");
            check(new TopStatus(true, 2, true, true, "test", DISABLED).mode == STANDARD, "Old protocol");
            check(new TopStatus(true, 3, false, true, "test", ALLOWED).mode == STANDARD, "Notifications off");
            check(new TopStatus(true, 3, true, false, "test", ALLOWED).mode == LIVE_UPDATE, "Focus denied");
            check(new TopStatus(true, 3, true, true, "", ALLOWED).mode == LIVE_UPDATE, "Missing configuration");
            check(new TopStatus(false, 3, true, true, "test", CHANNEL_MIN).mode == STANDARD, "Ineligible channel");
            Notification basic = roundTrip(new TopStatus(true, 3, true, false, "", UNAVAILABLE), false);
            check(!basic.extras.containsKey("miui.focus.param") && !basic.extras.containsKey("android.requestPromotedOngoing"), "Fallback");
            if (Build.VERSION.SDK_INT >= 36) {
                Notification live = roundTrip(new TopStatus(false, 0, true, false, "", ALLOWED), true);
                check(live.extras.getBoolean("android.requestPromotedOngoing") && "已静音".contentEquals(live.getShortCriticalText()), "Live update");
                check(!live.extras.containsKey("miui.focus.param"), "Xiaomi data on Android");
            }
            out.putString("result", "PASS: modes, icons, actions and notification parcel");
            finish(Activity.RESULT_OK, out);
        } catch (Throwable failure) {
            out.putString("error", Log.getStackTraceString(failure));
            finish(Activity.RESULT_CANCELED, out);
        }
    }
}
