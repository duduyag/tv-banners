package com.drdudu.tvbanners;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.graphics.Color;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

/** Simple settings screen, usable with the TV remote. */
public class MainActivity extends Activity {

    private TextView status;
    private EditText url;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            refreshStatus();
            handler.postDelayed(this, 2000);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        // Remote commands from the Windows "TV Banners Manager" (via adb):
        //   am start -n com.drdudu.tvbanners/.MainActivity --ez reload true
        //   am start -n com.drdudu.tvbanners/.MainActivity --ez show_now true
        //   … --es feed <playlist.json address> --ez reload true   (which list this TV shows)
        if (runCommand(getIntent())) {
            finish();
            return;
        }

        int pad = dp(40);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(pad, pad, pad, pad);
        root.setBackgroundColor(Color.parseColor("#101820"));

        TextView title = new TextView(this);
        title.setText("TV Banners");
        title.setTextColor(Color.WHITE);
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 30);
        root.addView(title);

        TextView sub = new TextView(this);
        sub.setText("Shows rotating banners in a corner of the screen on top of any app.  Version " + BuildConfig.VERSION_NAME);
        sub.setTextColor(Color.parseColor("#9FB3C8"));
        sub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        root.addView(sub);

        status = new TextView(this);
        status.setTextColor(Color.WHITE);
        status.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        status.setPadding(0, dp(16), 0, dp(16));
        root.addView(status);

        TextView urlLabel = new TextView(this);
        urlLabel.setText("Banner feed address (playlist.json):");
        urlLabel.setTextColor(Color.parseColor("#9FB3C8"));
        root.addView(urlLabel);

        url = new EditText(this);
        url.setSingleLine(true);
        url.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        url.setText(Prefs.feedUrl(this));
        url.setTextColor(Color.WHITE);
        root.addView(url, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.START);
        row.setPadding(0, dp(12), 0, 0);
        root.addView(row);

        Button start = button(row, "Save & start");
        Button show = button(row, "Show a banner now");
        Button perm = button(row, "Overlay permission");
        Button stop = button(row, "Stop banners");

        start.setOnClickListener(v -> {
            String u = url.getText().toString().trim();
            if (!u.isEmpty()) Prefs.setFeedUrl(this, u);
            Prefs.setEnabled(this, true);
            runService(OverlayService.ACTION_RELOAD);
            Toast.makeText(this, "Started - checking for banners…", Toast.LENGTH_SHORT).show();
        });
        show.setOnClickListener(v -> {
            Prefs.setEnabled(this, true);
            runService(OverlayService.ACTION_SHOW_NOW);
            Toast.makeText(this, "Press HOME to see it over another app", Toast.LENGTH_SHORT).show();
        });
        perm.setOnClickListener(v -> {
            try {
                startActivity(new Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                        Uri.parse("package:" + getPackageName())));
            } catch (ActivityNotFoundException e) {
                Toast.makeText(this, "Not available on this device - use the ADB command shown", Toast.LENGTH_LONG).show();
            }
        });
        stop.setOnClickListener(v -> {
            Prefs.setEnabled(this, false);
            stopService(new Intent(this, OverlayService.class));
            Toast.makeText(this, "Banners stopped", Toast.LENGTH_SHORT).show();
        });

        ScrollView sv = new ScrollView(this);
        sv.addView(root);
        setContentView(sv);
        start.requestFocus();

        if (Prefs.enabled(this)) runService(null);
    }

    /** A command that arrives while this screen is already open. */
    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        if (runCommand(intent) && url != null) url.setText(Prefs.feedUrl(this));
    }

    private boolean runCommand(Intent cmd) {
        if (cmd == null) return false;
        boolean reload = cmd.getBooleanExtra("reload", false), showNow = cmd.getBooleanExtra("show_now", false);
        if (!reload && !showNow) return false;
        String feed = cmd.getStringExtra("feed");
        if (feed != null && feed.startsWith("http")) Prefs.setFeedUrl(this, feed);
        Prefs.setEnabled(this, true);
        if (reload) runService(OverlayService.ACTION_RELOAD);
        if (showNow) runService(OverlayService.ACTION_SHOW_NOW);
        return true;
    }

    @Override
    protected void onResume() {
        super.onResume();
        handler.post(tick);
    }

    @Override
    protected void onPause() {
        handler.removeCallbacks(tick);
        super.onPause();
    }

    private void runService(String action) {
        Intent i = new Intent(this, OverlayService.class);
        if (action != null) i.setAction(action);
        startForegroundService(i);
    }

    private void refreshStatus() {
        boolean ok = Settings.canDrawOverlays(this);
        StringBuilder sb = new StringBuilder();
        sb.append("Overlay permission: ").append(ok ? "GRANTED ✔" : "MISSING ✘").append('\n');
        if (!ok) {
            sb.append("  Grant it from a computer with:\n  adb shell appops set ")
              .append(getPackageName()).append(" SYSTEM_ALERT_WINDOW allow\n");
        }
        sb.append("Banners: ").append(Prefs.enabled(this) ? "ON" : "OFF").append('\n');
        sb.append("Last update: ").append(Prefs.status(this));
        status.setText(sb.toString());
    }

    private Button button(LinearLayout row, String text) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.setMarginEnd(dp(12));
        row.addView(b, lp);
        return b;
    }

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }
}
