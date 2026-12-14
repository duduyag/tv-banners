package com.drdudu.tvbanners;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Starts the banner service automatically when the streamer boots or the app is updated. */
public class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        if (Prefs.enabled(context)) {
            try {
                context.startForegroundService(new Intent(context, OverlayService.class));
            } catch (Exception ignored) {
            }
        }
    }
}
