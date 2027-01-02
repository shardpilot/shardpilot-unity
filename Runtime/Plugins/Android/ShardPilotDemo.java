package com.shardpilot.unity;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;

/** A Custom Tab where supported, otherwise the phone's browser. */
public final class ShardPilotDemo {
    private ShardPilotDemo() {}

    public static boolean open(Activity activity, String url) {
        if (activity == null || activity.isFinishing() || activity.isDestroyed()) return false;
        Intent page = new Intent(Intent.ACTION_VIEW, Uri.parse(url));
        Bundle extras = new Bundle();
        extras.putBinder("android.support.customtabs.extra.SESSION", null);
        page.putExtras(extras);
        try {
            activity.startActivity(page);
            return true;
        } catch (ActivityNotFoundException | SecurityException unavailable) {
            return false;
        }
    }
}
