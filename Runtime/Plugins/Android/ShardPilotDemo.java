package com.shardpilot.unity;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.webkit.*;
import android.widget.FrameLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import java.io.ByteArrayInputStream;

/** An opaque activity leaves the game in its usual paused lifecycle. */
public final class ShardPilotDemo extends Activity {
    private static final int DARK = 0xff0f141c;
    private String address, base, listing;
    private FrameLayout panel;
    private WebView browser;
    private View spinner, retry;
    private final Runnable timeout = () -> { if (browser != null) failed(browser); };

    static String store(String url) {
        if (url == null || !url.matches("https://play\\.shpl\\.app/[23456789abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ]{16}#(google_play:[a-zA-Z0-9_.]{3,255}|link:[A-Za-z0-9_-]{21}[AQgw])")) return null;
        String value = url.substring(url.lastIndexOf(':') + 1);
        return (url.contains("#link:") ? "https://shpl.app/l/" : "https://play.google.com/store/apps/details?id=") + value;
    }

    public static boolean open(Activity activity, String url) {
        if (activity == null || activity.isFinishing() || activity.isDestroyed() || store(url) == null) return false;
        if (Build.VERSION.SDK_INT >= 24) {
            try {
                activity.startActivity(new Intent(activity, ShardPilotDemo.class).putExtra("demo", url));
                return true;
            } catch (ActivityNotFoundException | SecurityException unavailable) { /* Use the system tab below. */ }
        }
        return tab(activity, url);
    }

    private static boolean tab(Activity activity, String url) {
        Intent page = new Intent(Intent.ACTION_VIEW, Uri.parse(url));
        Bundle extras = new Bundle();
        extras.putBinder("android.support.customtabs.extra.SESSION", null);
        page.putExtras(extras);
        try {
            activity.startActivity(page);
            return true;
        } catch (ActivityNotFoundException | SecurityException unavailable) { return false; }
    }

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        address = getIntent().getStringExtra("demo");
        listing = store(address);
        if (listing == null) { finish(); return; }
        base = address.substring(0, address.indexOf('#'));
        panel = new FrameLayout(this);
        panel.setBackgroundColor(DARK);
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
            panel.setOnApplyWindowInsetsListener((v, insets) -> {
                android.graphics.Insets safe = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                v.setPadding(safe.left, safe.top, safe.right, 0);
                // The page also uses CSS safe-area insets. Forward only what remains.
                return insets.inset(safe.left, safe.top, safe.right, 0);
            });
        }
        setContentView(panel);
        spinner = new ProgressBar(this);
        panel.addView(spinner, new FrameLayout.LayoutParams(dp(38), dp(38), Gravity.CENTER));
        retry = button("↻", "Try again", Gravity.CENTER, v -> load());
        button(null, "Close", Gravity.TOP | Gravity.LEFT, v -> finish());
        load();
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private View button(String text, String label, int gravity, View.OnClickListener press) {
        TextView button = text != null ? new TextView(this) : new TextView(this) {
            final Paint ink = new Paint(Paint.ANTI_ALIAS_FLAG);
            @Override protected void onDraw(Canvas canvas) {
                ink.setColor(Color.WHITE);
                ink.setStrokeWidth(dp(2));
                ink.setStrokeCap(Paint.Cap.ROUND);
                float x = getWidth() / 2f, y = getHeight() / 2f, r = dp(7);
                canvas.drawLine(x - r, y - r, x + r, y + r, ink);
                canvas.drawLine(x - r, y + r, x + r, y - r, ink);
            }
        };
        button.setContentDescription(label);
        button.setText(text);
        button.setTextSize(28);
        button.setTextColor(Color.WHITE);
        button.setBackgroundColor(DARK);
        button.setGravity(Gravity.CENTER);
        button.setOnClickListener(press);
        FrameLayout.LayoutParams bounds = new FrameLayout.LayoutParams(dp(48), dp(48), gravity);
        if (gravity != Gravity.CENTER) bounds.setMargins(dp(2), dp(2), 0, 0);
        panel.addView(button, bounds);
        return button;
    }

    private void load() {
        retry.setVisibility(View.GONE);
        spinner.setVisibility(View.VISIBLE);
        try {
            WebView web = new WebView(this);
            browser = web;
            web.setBackgroundColor(DARK);
            web.setVisibility(View.INVISIBLE);
            web.getSettings().setAllowFileAccess(false);
            web.getSettings().setAllowContentAccess(false);
            web.getSettings().setJavaScriptEnabled(true);
            web.setWebViewClient(new Client());
            panel.addView(web, 0);
            web.loadUrl(address + "&close");
            panel.postDelayed(timeout, 20000);
        } catch (RuntimeException unavailable) { fallback(); }
    }

    private void release() {
        WebView web = browser;
        browser = null;
        if (web == null) return;
        panel.removeCallbacks(timeout);
        panel.removeView(web);
        web.destroy();
    }
    private void failed(WebView web) {
        if (browser != web) return;
        release();
        spinner.setVisibility(View.GONE);
        retry.setVisibility(View.VISIBLE);
    }
    private void fallback() {
        release();
        tab(this, address);
        finish();
    }
    @Override protected void onPause() { if (browser != null) browser.onPause(); super.onPause(); }
    @Override protected void onResume() { super.onResume(); if (browser != null) browser.onResume(); }
    @Override protected void onDestroy() { release(); super.onDestroy(); }

    private final class Client extends WebViewClient {
        private boolean local(WebResourceRequest request) {
            String url = request.getUrl().toString();
            return request.isForMainFrame() ? url.equals(base) || url.equals(address + "&close") : url.startsWith(base + "/");
        }
        @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            if (browser != view) return true;
            if (local(request)) return false;
            if (request.isForMainFrame() && request.hasGesture() && listing.equals(request.getUrl().toString())) {
                try { startActivity(new Intent(Intent.ACTION_VIEW, request.getUrl())); }
                catch (ActivityNotFoundException | SecurityException unavailable) { /* Keep the close control. */ }
            }
            return true;
        }
        @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
            String scheme = request.getUrl().getScheme();
            if (local(request) || (!request.isForMainFrame() && ("data".equals(scheme) || "blob".equals(scheme)))) return null;
            return new WebResourceResponse("text/plain", "UTF-8", new ByteArrayInputStream(new byte[0]));
        }
        @Override public void onPageCommitVisible(WebView view, String url) {
            if (browser != view) return;
            panel.removeCallbacks(timeout);
            view.setVisibility(View.VISIBLE);
            spinner.setVisibility(View.GONE);
        }
        @Override public void onReceivedError(WebView view, WebResourceRequest req, WebResourceError error) {
            if (req.isForMainFrame()) failed(view);
        }
        @Override public void onReceivedHttpError(WebView view, WebResourceRequest req, WebResourceResponse response) {
            if (req.isForMainFrame()) failed(view);
        }
        @Override public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            if (browser == view) fallback();
            return true;
        }
    }
}
