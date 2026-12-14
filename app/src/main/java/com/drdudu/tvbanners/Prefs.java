package com.drdudu.tvbanners;

import android.content.Context;
import android.content.SharedPreferences;

final class Prefs {
    private Prefs() {}

    static SharedPreferences sp(Context c) {
        return c.getSharedPreferences("tvbanners", Context.MODE_PRIVATE);
    }

    static String feedUrl(Context c) {
        return sp(c).getString("feedUrl", BuildConfig.DEFAULT_FEED_URL);
    }

    static void setFeedUrl(Context c, String url) {
        sp(c).edit().putString("feedUrl", url).apply();
    }

    static boolean enabled(Context c) {
        return sp(c).getBoolean("enabled", true);
    }

    static void setEnabled(Context c, boolean on) {
        sp(c).edit().putBoolean("enabled", on).apply();
    }

    static String status(Context c) {
        return sp(c).getString("status", "Not updated yet");
    }

    static void setStatus(Context c, String s) {
        sp(c).edit().putString("status", s).apply();
    }
}
