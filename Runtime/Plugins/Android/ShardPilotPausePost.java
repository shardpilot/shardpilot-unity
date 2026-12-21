package com.shardpilot.unity;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;

/** Called on a managed worker. Neither the upload nor the reply needs a frame. */
public final class ShardPilotPausePost {
    public static String[] send(String endpoint, String bearer, String identity,
                                byte[] body, boolean gzip, int timeoutMs) throws Exception {
        FutureTask<String[]> send = new FutureTask<>(() -> {
            HttpURLConnection http = (HttpURLConnection) new URL(endpoint).openConnection();
            try {
                http.setInstanceFollowRedirects(false);
                http.setUseCaches(false);
                http.setConnectTimeout(timeoutMs);
                http.setReadTimeout(timeoutMs);
                http.setRequestMethod("POST");
                http.setDoOutput(true);
                http.setFixedLengthStreamingMode(body.length);
                http.setRequestProperty("Content-Type", "application/json");
                http.setRequestProperty("Authorization", "Bearer " + bearer);
                http.setRequestProperty("X-ShardPilot-SDK", identity);
                if (gzip) http.setRequestProperty("Content-Encoding", "gzip");
                try (OutputStream stream = http.getOutputStream()) {
                    stream.write(body);
                }
                int status = http.getResponseCode();
                ByteArrayOutputStream bytes = new ByteArrayOutputStream();
                try (InputStream stream = status >= 400 ? http.getErrorStream() : http.getInputStream()) {
                    if (stream != null) {
                        byte[] buffer = new byte[4096];
                        int count;
                        while ((count = stream.read(buffer)) != -1) bytes.write(buffer, 0, count);
                    }
                }
                return new String[] { Integer.toString(status), http.getHeaderField("Retry-After"),
                    new String(bytes.toByteArray(), StandardCharsets.UTF_8) };
            } finally {
                http.disconnect();
            }
        });
        new Thread(send, "ShardPilot pause upload").start();
        try {
            return send.get(timeoutMs, TimeUnit.MILLISECONDS);
        } finally {
            send.cancel(true);
        }
    }
}
