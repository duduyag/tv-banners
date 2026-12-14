package com.drdudu.tvbanners;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.net.URL;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Calendar;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/** The banner playlist downloaded from playlist.json. */
final class Playlist {

    // ---- global settings (all optional in the JSON) ----
    int intervalSeconds = 300;     // gap between appearances
    int durationSeconds = 15;      // how long an image banner stays on screen
    int maxVideoSeconds = 60;      // safety cap for videos without a duration
    int firstDelaySeconds = 15;    // delay before the first banner after start/boot
    int widthPercent = 28;         // banner width as % of screen width
    int marginPercent = 4;         // distance from the screen edge (% of width)
    int refreshMinutes = 10;       // how often to check for new content
    String position = "bottom-right";
    String activeHours = "";       // e.g. "08:00-20:00" (empty = always)
    Set<Integer> activeDays = null; // e.g. ["sun","mon",...] (null = every day)
    boolean mute = true;
    String background = "#E6101820";
    String textColor = "#FFFFFF";
    String accentColor = "#4FC3F7";

    final List<Item> items = new ArrayList<>();

    static final class Item {
        String type = "image";
        String url = "";
        String title = "";
        String text = "";
        String v = "";
        String from = "";
        String until = "";
        int durationSeconds = 0;
        File local;
    }

    static Playlist parse(String json, String baseUrl) throws Exception {
        JSONObject root = new JSONObject(json);
        Playlist p = new Playlist();
        JSONObject s = root.optJSONObject("settings");
        if (s != null) {
            p.intervalSeconds = s.optInt("intervalSeconds", p.intervalSeconds);
            p.durationSeconds = s.optInt("durationSeconds", p.durationSeconds);
            p.maxVideoSeconds = s.optInt("maxVideoSeconds", p.maxVideoSeconds);
            p.firstDelaySeconds = s.optInt("firstDelaySeconds", p.firstDelaySeconds);
            p.widthPercent = s.optInt("widthPercent", p.widthPercent);
            p.marginPercent = s.optInt("marginPercent", p.marginPercent);
            p.refreshMinutes = s.optInt("refreshMinutes", p.refreshMinutes);
            p.position = s.optString("position", p.position);
            p.activeHours = s.optString("activeHours", p.activeHours);
            p.mute = s.optBoolean("mute", p.mute);
            p.background = s.optString("background", p.background);
            p.textColor = s.optString("textColor", p.textColor);
            p.accentColor = s.optString("accentColor", p.accentColor);
            JSONArray days = s.optJSONArray("activeDays");
            if (days != null && days.length() > 0) {
                p.activeDays = new HashSet<>();
                for (int i = 0; i < days.length(); i++) {
                    int d = dayIndex(days.optString(i, ""));
                    if (d > 0) p.activeDays.add(d);
                }
                if (p.activeDays.isEmpty()) p.activeDays = null;
            }
        }
        JSONArray arr = root.optJSONArray("items");
        URL base = new URL(baseUrl);
        if (arr != null) {
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.optJSONObject(i);
                if (o == null) continue;
                String f = o.optString("url", o.optString("file", ""));
                if (f.isEmpty()) continue;
                Item it = new Item();
                it.url = new URL(base, f).toString();
                it.type = o.optString("type", guessType(f));
                it.title = o.optString("title", "");
                it.text = o.optString("text", "");
                it.v = o.optString("v", "");
                it.from = o.optString("from", "");
                it.until = o.optString("until", "");
                it.durationSeconds = o.optInt("durationSeconds", 0);
                p.items.add(it);
            }
        }
        return p;
    }

    static String guessType(String name) {
        String n = name.toLowerCase(Locale.ROOT);
        if (n.matches(".*\\.(mp4|webm|mkv|m4v|mov|3gp)(\\?.*)?$")) return "video";
        return "image";
    }

    boolean isActiveNow() {
        Calendar c = Calendar.getInstance();
        if (activeDays != null && !activeDays.contains(c.get(Calendar.DAY_OF_WEEK))) return false;
        if (activeHours == null || activeHours.trim().isEmpty()) return true;
        try {
            String[] parts = activeHours.split("-");
            int a = toMinutes(parts[0]);
            int b = toMinutes(parts[1]);
            int now = c.get(Calendar.HOUR_OF_DAY) * 60 + c.get(Calendar.MINUTE);
            if (a <= b) return now >= a && now < b;
            return now >= a || now < b; // overnight range
        } catch (Exception e) {
            return true;
        }
    }

    boolean inDateRange(Item it) {
        String today = new SimpleDateFormat("yyyy-MM-dd", Locale.ROOT).format(Calendar.getInstance().getTime());
        if (!it.from.isEmpty() && today.compareTo(it.from) < 0) return false;
        if (!it.until.isEmpty() && today.compareTo(it.until) > 0) return false;
        return true;
    }

    private static int toMinutes(String s) {
        String[] x = s.trim().split(":");
        int h = Integer.parseInt(x[0].trim());
        int m = x.length > 1 ? Integer.parseInt(x[1].trim()) : 0;
        return h * 60 + m;
    }

    private static int dayIndex(String d) {
        String k = d.trim().toLowerCase(Locale.ROOT);
        if (k.length() > 3) k = k.substring(0, 3);
        switch (k) {
            case "sun": return Calendar.SUNDAY;
            case "mon": return Calendar.MONDAY;
            case "tue": return Calendar.TUESDAY;
            case "wed": return Calendar.WEDNESDAY;
            case "thu": return Calendar.THURSDAY;
            case "fri": return Calendar.FRIDAY;
            case "sat": return Calendar.SATURDAY;
            default: return -1;
        }
    }
}
