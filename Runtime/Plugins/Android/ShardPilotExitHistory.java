package com.shardpilot.unity;

import android.app.Activity;
import android.app.ActivityManager;
import android.app.ApplicationExitInfo;
import android.os.Build;
import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.List;

/** One pass over the application's exit history. Details are read on demand. */
public final class ShardPilotExitHistory {
    private final List<ApplicationExitInfo> rows;

    private ShardPilotExitHistory(List<ApplicationExitInfo> rows) {
        this.rows = rows;
    }

    public static ShardPilotExitHistory open(Activity activity) {
        if (Build.VERSION.SDK_INT < 30 || activity == null) return null;
        try {
            ActivityManager manager = activity.getSystemService(ActivityManager.class);
            if (manager == null) return null;
            // The reporter sorts the complete history before applying its per-pass limit.
            List<ApplicationExitInfo> rows = manager.getHistoricalProcessExitReasons(activity.getPackageName(), 0, 0);
            return rows == null ? null : new ShardPilotExitHistory(rows);
        } catch (RuntimeException unavailable) {
            return null;
        }
    }

    // Reserved by explicit host opt-in. Only a fixed prefix and the SDK
    // configuration scope go into Android's per-process slot.
    private static byte[] marker(String scope) {
        return ("sp-exit-v1:" + scope).getBytes(StandardCharsets.US_ASCII);
    }

    public static boolean mark(ActivityManager manager, String scope) {
        if (Build.VERSION.SDK_INT < 30) return false;
        manager.setProcessStateSummary(marker(scope));
        return true;
    }

    public boolean marked(int index, String scope) {
        return java.util.Arrays.equals(marker(scope), rows.get(index).getProcessStateSummary());
    }

    public long[] identities() {
        long[] ids = new long[rows.size() * 4];
        int offset = 0;
        for (ApplicationExitInfo row : rows) {
            ids[offset++] = row.getTimestamp();
            ids[offset++] = row.getReason();
            ids[offset++] = row.getPid();
            ids[offset++] = row.getDefiningUid();
        }
        return ids;
    }

    public String description(int index) {
        return rows.get(index).getDescription();
    }

    // Normalize line endings and retain one extra scalar to signal truncation.
    public String trace(int index, int limit) {
        if (limit <= 0) return null;
        try {
            InputStream stream = rows.get(index).getTraceInputStream();
            if (stream == null) return null;
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
                StringBuilder text = new StringBuilder();
                boolean afterCR = false;
                int bytes = 0;
                while (bytes <= limit) {
                    int c = reader.read();
                    if (c < 0) {
                        if (text.length() > 0 && text.charAt(text.length() - 1) != '\n') text.append('\n');
                        break;
                    }
                    if (afterCR && c == '\n') { afterCR = false; continue; }
                    afterCR = c == '\r';
                    if (afterCR) c = '\n';
                    if (Character.isHighSurrogate((char)c)) {
                        int low = reader.read();
                        if (low < 0 || !Character.isLowSurrogate((char)low)) return null;
                        c = Character.toCodePoint((char)c, (char)low);
                    }
                    text.appendCodePoint(c);
                    bytes += c < 128 ? 1 : c < 2048 ? 2 : c < 65536 ? 3 : 4;
                }
                return text.length() == 0 ? null : text.toString();
            }
        } catch (IOException | RuntimeException unavailable) {
            return null;
        }
    }

    // Null means unavailable. An empty array signals overflow without copying a partial payload.
    public byte[] tombstone(int index, int limit) {
        if (limit <= 0) return null;
        try (InputStream stream = rows.get(index).getTraceInputStream()) {
            if (stream == null) return null;
            byte[] chunk = new byte[65536];
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            while (true) {
                int remaining = limit - out.size();
                int count = stream.read(chunk, 0, remaining >= chunk.length ? chunk.length : remaining + 1);
                if (count < 0) return out.size() == 0 ? null : out.toByteArray();
                if (count == 0) return null;
                if (count > remaining) return new byte[0];
                out.write(chunk, 0, count);
            }
        } catch (IOException | RuntimeException unavailable) {
            return null;
        }
    }
}
