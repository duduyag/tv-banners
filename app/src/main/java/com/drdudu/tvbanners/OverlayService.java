package com.drdudu.tvbanners;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.SurfaceTexture;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.media.MediaPlayer;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.Settings;
import android.text.TextUtils;
import android.util.DisplayMetrics;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.Surface;
import android.view.TextureView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Runs in the background, downloads the playlist + media, and shows a small banner
 * "cube" on top of whatever is playing on the TV, rotating through the items.
 */
public class OverlayService extends Service {

    static final String ACTION_SHOW_NOW = "com.drdudu.tvbanners.SHOW_NOW";
    static final String ACTION_RELOAD = "com.drdudu.tvbanners.RELOAD";
    private static final String TAG = "TvBanners";
    private static final String CHANNEL = "tvbanners";

    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private WindowManager wm;
    private View currentCard;
    private volatile Playlist playlist;
    private volatile String playlistFeed = "";
    private int nextIndex = 0;
    private boolean loopsStarted = false;

    // ---------------------------------------------------------------- lifecycle

    @Override
    public void onCreate() {
        super.onCreate();
        wm = (WindowManager) getSystemService(WINDOW_SERVICE);
        startForeground(1, buildNotification());
        io.execute(this::loadCachedPlaylist);
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent != null ? intent.getAction() : null;
        if (!loopsStarted) {
            loopsStarted = true;
            main.post(refreshTask);
            Playlist p = playlist;
            int first = p != null ? p.firstDelaySeconds : 15;
            main.postDelayed(showTask, Math.max(2, first) * 1000L);
        }
        if (ACTION_SHOW_NOW.equals(action)) {
            main.removeCallbacks(showTask);
            hideCard(false);
            main.postDelayed(showTask, 500);
        } else if (ACTION_RELOAD.equals(action)) {
            // The TV now belongs to another list: stop showing the previous one right away.
            if (!Prefs.feedUrl(this).equals(playlistFeed)) {
                playlist = null;
                hideCard(false);
                main.removeCallbacks(showTask);
                main.postDelayed(showTask, 5000);
            }
            main.removeCallbacks(refreshTask);
            io.execute(() -> refreshBlocking(true));
            main.postDelayed(refreshTask, 10 * 60_000L);
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        main.removeCallbacksAndMessages(null);
        hideCard(false);
        io.shutdownNow();
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    private Notification buildNotification() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        NotificationChannel ch = new NotificationChannel(CHANNEL, "TV Banners", NotificationManager.IMPORTANCE_MIN);
        nm.createNotificationChannel(ch);
        return new Notification.Builder(this, CHANNEL)
                .setContentTitle("TV Banners is running")
                .setSmallIcon(R.drawable.icon)
                .setOngoing(true)
                .build();
    }

    // ---------------------------------------------------------------- timers

    private final Runnable refreshTask = new Runnable() {
        @Override
        public void run() {
            io.execute(() -> refreshBlocking(false));
            Playlist p = playlist;
            long minutes = p != null ? Math.max(1, p.refreshMinutes) : 10;
            main.postDelayed(this, minutes * 60_000L);
        }
    };

    private final Runnable showTask = new Runnable() {
        @Override
        public void run() {
            boolean shown = showNext();
            if (!shown) {
                // Nothing to show right now (outside hours / no content yet): check again soon.
                Playlist p = playlist;
                long gap = p != null ? Math.max(5, p.intervalSeconds) : 30;
                main.postDelayed(this, Math.min(gap, 60) * 1000L);
            }
            // If shown, the hide step schedules the next appearance.
        }
    };

    private final Runnable hideRunnable = new Runnable() {
        @Override
        public void run() {
            hideCard(true);
            scheduleNextShow();
        }
    };

    private void scheduleNextShow() {
        main.removeCallbacks(showTask);
        Playlist p = playlist;
        long gap = p != null ? Math.max(5, p.intervalSeconds) : 300;
        main.postDelayed(showTask, gap * 1000L);
    }

    // ---------------------------------------------------------------- downloading

    private void loadCachedPlaylist() {
        try {
            File f = new File(getFilesDir(), "playlist.json");
            String base = Prefs.sp(this).getString("cachedBase", null);
            if (!f.exists() || base == null || !base.equals(Prefs.feedUrl(this))) return;
            Playlist p = Playlist.parse(readFile(f), base);
            File mediaDir = new File(getFilesDir(), "media");
            for (Playlist.Item it : p.items) {
                File m = new File(mediaDir, cacheName(it));
                if (m.exists() && m.length() > 0) it.local = m;
            }
            if (playlist == null) {
                playlist = p;
                playlistFeed = base;
            }
        } catch (Exception e) {
            Log.w(TAG, "cached playlist unreadable", e);
        }
    }

    private void refreshBlocking(boolean asked) {
        String feed = Prefs.feedUrl(this);
        if (feed.isEmpty()) {
            Prefs.setStatus(this, "Waiting for banners - send them from TV Banners Manager on the computer");
            return;
        }
        // A list kept on a computer is sent by that computer, there is nothing to check in between.
        if (!asked && Prefs.isLocalFeed(feed)) return;
        String time = new SimpleDateFormat("dd/MM HH:mm", Locale.ROOT).format(new Date());
        try {
            String json = new String(httpGet(feed + (feed.contains("?") ? "&" : "?") + "t=" + System.currentTimeMillis()),
                    StandardCharsets.UTF_8);
            Playlist p = Playlist.parse(json, feed);
            File mediaDir = new File(getFilesDir(), "media");
            //noinspection ResultOfMethodCallIgnored
            mediaDir.mkdirs();
            Set<String> keep = new HashSet<>();
            int ok = 0, failed = 0;
            for (Playlist.Item it : p.items) {
                String name = cacheName(it);
                keep.add(name);
                File f = new File(mediaDir, name);
                if (!f.exists() || f.length() == 0) {
                    try {
                        String u = it.url;
                        if (!it.v.isEmpty()) u = u + (u.contains("?") ? "&" : "?") + "v=" + it.v;
                        download(u, f);
                    } catch (Exception e) {
                        Log.w(TAG, "download failed " + it.url, e);
                        failed++;
                        continue;
                    }
                }
                it.local = f;
                ok++;
            }
            File[] all = mediaDir.listFiles();
            if (all != null) {
                for (File f : all) {
                    if (!keep.contains(f.getName())) {
                        //noinspection ResultOfMethodCallIgnored
                        f.delete();
                    }
                }
            }
            writeFile(new File(getFilesDir(), "playlist.json"), json);
            Prefs.sp(this).edit().putString("cachedBase", feed).apply();
            playlist = p;
            playlistFeed = feed;
            if (Prefs.isLocalFeed(feed)) {
                try {
                    httpGet(feed.substring(0, feed.lastIndexOf('/') + 1) + "done?ok=" + ok + "&failed=" + failed);
                } catch (Exception e) {
                    Log.w(TAG, "could not confirm", e);
                }
            }
            Prefs.setStatus(this, "Updated " + time + " - " + ok + " banner(s) ready"
                    + (failed > 0 ? ", " + failed + " failed to download" : ""));
        } catch (Exception e) {
            Log.w(TAG, "refresh failed", e);
            Prefs.setStatus(this, "Update failed " + time + ": " + e.getMessage()
                    + (playlist != null ? " (showing saved banners)" : ""));
        }
    }

    private static byte[] httpGet(String url) throws IOException {
        HttpURLConnection c = open(url);
        try (InputStream in = c.getInputStream(); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            copy(in, out);
            return out.toByteArray();
        } finally {
            c.disconnect();
        }
    }

    private static void download(String url, File target) throws IOException {
        File tmp = new File(target.getPath() + ".part");
        HttpURLConnection c = open(url);
        try (InputStream in = c.getInputStream(); OutputStream out = new FileOutputStream(tmp)) {
            copy(in, out);
        } finally {
            c.disconnect();
        }
        if (!tmp.renameTo(target)) throw new IOException("could not save " + target.getName());
    }

    private static HttpURLConnection open(String url) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        c.setConnectTimeout(15000);
        c.setReadTimeout(60000);
        c.setInstanceFollowRedirects(true);
        c.setUseCaches(false);
        int code = c.getResponseCode();
        if (code != 200) {
            c.disconnect();
            throw new IOException("HTTP " + code);
        }
        return c;
    }

    private static void copy(InputStream in, OutputStream out) throws IOException {
        byte[] buf = new byte[64 * 1024];
        int n;
        while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
    }

    private static String readFile(File f) throws IOException {
        try (InputStream in = new FileInputStream(f); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            copy(in, out);
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static void writeFile(File f, String s) throws IOException {
        try (OutputStream out = new FileOutputStream(f)) {
            out.write(s.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static String cacheName(Playlist.Item it) {
        String ext = "";
        String path = it.url;
        int q = path.indexOf('?');
        if (q >= 0) path = path.substring(0, q);
        int dot = path.lastIndexOf('.');
        if (dot >= 0 && path.length() - dot <= 5) ext = path.substring(dot).toLowerCase(Locale.ROOT);
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-1");
            byte[] d = md.digest((it.url + "|" + it.v).getBytes(StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 12; i++) sb.append(String.format(Locale.ROOT, "%02x", d[i]));
            return sb + ext;
        } catch (Exception e) {
            return Integer.toHexString((it.url + "|" + it.v).hashCode()) + ext;
        }
    }

    // ---------------------------------------------------------------- showing

    private boolean showNext() {
        Playlist p = playlist;
        if (p == null || !Prefs.enabled(this) || !Settings.canDrawOverlays(this) || !p.isActiveNow()) return false;
        List<Playlist.Item> eligible = new ArrayList<>();
        for (Playlist.Item it : p.items) {
            if (it.local != null && it.local.exists() && p.inDateRange(it)) eligible.add(it);
        }
        if (eligible.isEmpty()) return false;
        Playlist.Item it = eligible.get(nextIndex % eligible.size());
        nextIndex++;
        try {
            showCard(p, it);
            return true;
        } catch (Exception e) {
            Log.w(TAG, "could not show " + it.url, e);
            hideCard(false);
            return false;
        }
    }

    private void showCard(Playlist p, Playlist.Item it) throws IOException {
        hideCard(false);

        DisplayMetrics dm = new DisplayMetrics();
        //noinspection deprecation
        wm.getDefaultDisplay().getRealMetrics(dm);
        int screenW = dm.widthPixels;
        int screenH = dm.heightPixels;
        int cardW = screenW * clamp(p.widthPercent, 10, 70) / 100;
        int margin = screenW * clamp(p.marginPercent, 0, 15) / 100;
        int pad = Math.max(6, cardW / 28);
        final int innerW = cardW - 2 * pad;
        final int maxMediaH = screenH * 50 / 100;

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(pad, pad, pad, pad);
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(color(p.background, 0xE6101820));
        bg.setCornerRadius(cardW / 22f);
        bg.setStroke(Math.max(2, cardW / 220), color(p.accentColor, 0xFF4FC3F7));
        card.setBackground(bg);

        boolean isVideo = "video".equalsIgnoreCase(it.type);
        if (!isVideo) {
            Bitmap bmp = decodeScaled(it.local, innerW);
            if (bmp == null) throw new IOException("unreadable image");
            int[] wh = fit(innerW, maxMediaH, bmp.getWidth(), bmp.getHeight());
            ImageView iv = new ImageView(this);
            iv.setImageBitmap(bmp);
            iv.setScaleType(ImageView.ScaleType.FIT_CENTER);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(wh[0], wh[1]);
            lp.gravity = Gravity.CENTER_HORIZONTAL;
            card.addView(iv, lp);
        } else {
            final TextureView tv = new TextureView(this);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(innerW, innerW * 9 / 16);
            lp.gravity = Gravity.CENTER_HORIZONTAL;
            card.addView(tv, lp);
            final Playlist fp = p;
            final Playlist.Item fitem = it;
            final View fcard = card;
            tv.setSurfaceTextureListener(new TextureView.SurfaceTextureListener() {
                @Override
                public void onSurfaceTextureAvailable(SurfaceTexture st, int w, int h) {
                    startVideo(fp, fitem, tv, st, innerW, maxMediaH, fcard);
                }

                @Override
                public void onSurfaceTextureSizeChanged(SurfaceTexture st, int w, int h) {
                }

                @Override
                public boolean onSurfaceTextureDestroyed(SurfaceTexture st) {
                    Object tag = tv.getTag();
                    if (tag instanceof MediaPlayer) {
                        try {
                            ((MediaPlayer) tag).release();
                        } catch (Exception ignored) {
                        }
                        tv.setTag(null);
                    }
                    return true;
                }

                @Override
                public void onSurfaceTextureUpdated(SurfaceTexture st) {
                }
            });
        }

        int textColor = color(p.textColor, Color.WHITE);
        if (!TextUtils.isEmpty(it.title)) {
            TextView t = makeText(it.title, cardW / 15f, textColor, true);
            t.setPadding(0, pad / 2, 0, 0);
            t.setMaxLines(2);
            card.addView(t, new LinearLayout.LayoutParams(innerW, ViewGroup.LayoutParams.WRAP_CONTENT));
        }
        if (!TextUtils.isEmpty(it.text)) {
            TextView t = makeText(it.text, cardW / 21f, textColor, false);
            t.setPadding(0, pad / 3, 0, 0);
            t.setMaxLines(4);
            card.addView(t, new LinearLayout.LayoutParams(innerW, ViewGroup.LayoutParams.WRAP_CONTENT));
        }

        WindowManager.LayoutParams wlp = new WindowManager.LayoutParams(
                cardW,
                WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                        | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
                        | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
                PixelFormat.TRANSLUCENT);
        wlp.gravity = gravityFor(p.position);
        wlp.x = margin;
        wlp.y = margin;

        card.setAlpha(0f);
        wm.addView(card, wlp);
        currentCard = card;
        card.animate().alpha(1f).setDuration(700).start();

        int seconds;
        if (isVideo) seconds = it.durationSeconds > 0 ? it.durationSeconds : Math.max(5, p.maxVideoSeconds);
        else seconds = it.durationSeconds > 0 ? it.durationSeconds : Math.max(3, p.durationSeconds);
        main.removeCallbacks(hideRunnable);
        main.postDelayed(hideRunnable, seconds * 1000L);
    }

    private void startVideo(Playlist p, Playlist.Item it, final TextureView tv, SurfaceTexture st,
                            final int innerW, final int maxH, final View card) {
        MediaPlayer mp = new MediaPlayer();
        tv.setTag(mp);
        try {
            mp.setDataSource(it.local.getAbsolutePath());
            mp.setSurface(new Surface(st));
            // With a fixed duration the video loops until the time is up; otherwise it plays once.
            mp.setLooping(it.durationSeconds > 0);
            if (p.mute) mp.setVolume(0f, 0f);
            mp.setOnVideoSizeChangedListener((m, w, h) -> {
                if (w <= 0 || h <= 0) return;
                int[] wh = fit(innerW, maxH, w, h);
                ViewGroup.LayoutParams l = tv.getLayoutParams();
                if (l.width != wh[0] || l.height != wh[1]) {
                    l.width = wh[0];
                    l.height = wh[1];
                    tv.setLayoutParams(l);
                }
            });
            mp.setOnPreparedListener(MediaPlayer::start);
            mp.setOnCompletionListener(m -> {
                if (currentCard == card) {
                    main.removeCallbacks(hideRunnable);
                    hideRunnable.run();
                }
            });
            mp.setOnErrorListener((m, what, extra) -> {
                if (currentCard == card) {
                    main.removeCallbacks(hideRunnable);
                    main.post(hideRunnable);
                }
                return true;
            });
            mp.prepareAsync();
        } catch (Exception e) {
            Log.w(TAG, "video failed", e);
            if (currentCard == card) {
                main.removeCallbacks(hideRunnable);
                main.post(hideRunnable);
            }
        }
    }

    private void hideCard(boolean animate) {
        main.removeCallbacks(hideRunnable);
        final View v = currentCard;
        currentCard = null;
        if (v == null) return;
        if (animate) {
            v.animate().alpha(0f).setDuration(600).withEndAction(() -> removeView(v)).start();
        } else {
            v.animate().cancel();
            removeView(v);
        }
    }

    private void removeView(View v) {
        try {
            if (v.isAttachedToWindow()) wm.removeView(v);
        } catch (Exception ignored) {
        }
    }

    // ---------------------------------------------------------------- helpers

    private TextView makeText(String s, float px, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextColor(color);
        t.setTextSize(TypedValue.COMPLEX_UNIT_PX, px);
        if (bold) t.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        t.setEllipsize(TextUtils.TruncateAt.END);
        // Works for both Hebrew (RTL) and English (LTR) text.
        t.setTextDirection(View.TEXT_DIRECTION_FIRST_STRONG);
        t.setTextAlignment(View.TEXT_ALIGNMENT_TEXT_START);
        t.setShadowLayer(3f, 0f, 1f, 0x99000000);
        return t;
    }

    private static Bitmap decodeScaled(File f, int targetW) {
        BitmapFactory.Options o = new BitmapFactory.Options();
        o.inJustDecodeBounds = true;
        BitmapFactory.decodeFile(f.getAbsolutePath(), o);
        if (o.outWidth <= 0) return null;
        int s = 1;
        while (o.outWidth / (s * 2) >= targetW) s *= 2;
        o.inJustDecodeBounds = false;
        o.inSampleSize = s;
        return BitmapFactory.decodeFile(f.getAbsolutePath(), o);
    }

    /** Fit media of size w x h into maxW x maxH keeping the aspect ratio. */
    private static int[] fit(int maxW, int maxH, int w, int h) {
        int nw = maxW;
        int nh = Math.round(maxW * (h / (float) w));
        if (nh > maxH) {
            nh = maxH;
            nw = Math.round(maxH * (w / (float) h));
        }
        return new int[]{Math.max(1, nw), Math.max(1, nh)};
    }

    private static int gravityFor(String pos) {
        String p = pos == null ? "" : pos.toLowerCase(Locale.ROOT);
        int v = p.startsWith("top") ? Gravity.TOP : Gravity.BOTTOM;
        int h = p.endsWith("left") ? Gravity.LEFT : Gravity.RIGHT;
        return v | h;
    }

    private static int clamp(int v, int lo, int hi) {
        return Math.max(lo, Math.min(hi, v));
    }

    private static int color(String s, int fallback) {
        try {
            return Color.parseColor(s.trim());
        } catch (Exception e) {
            return fallback;
        }
    }
}
