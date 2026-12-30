package com.drdudu.tvbanners;

import android.content.Context;
import android.content.SharedPreferences;

final class Prefs {
    private Prefs() {}

    static SharedPreferences sp(Context c) {
        return c.getSharedPreferences("tvbanners", Context.MODE_PRIVATE);
    }

    static String feedUrl(Context c) {
        String set = sp(c).getString("feedUrl", null);
        if (set != null) return set;
        // Installed before every place had its own list: keep showing what this TV already shows.
        // A new TV starts empty until a computer sends it something.
        return sp(c).getString("cachedBase", "");
    }

    static void setFeedUrl(Context c, String url) {
        sp(c).edit().putString("feedUrl", url).apply();
    }

    /** The list lives on a nearby computer and is only reachable while that computer is sending it. */
    static boolean isLocalFeed(String url) {
        return url.startsWith("http://127.0.0.1:");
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
