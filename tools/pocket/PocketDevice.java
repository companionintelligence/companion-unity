package computer.ci.avatar;

import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.speech.tts.TextToSpeech;
import android.speech.tts.Voice;
import java.io.*;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.Locale;
import java.util.Set;

// Owned by one Unity PocketAvatarClient. No network, camera or microphone permissions.
public final class PocketDevice {
    private volatile String path;
    private volatile boolean closed;
    private TextToSpeech voice;
    private boolean initialized;
    private int sequence;

    public PocketDevice(Context context, String sha, long bytes) {
        Context app = context.getApplicationContext();
        new Thread(() -> {
            try {
                path = install(app, sha, bytes);
            } catch (Exception failure) {
                path = "";
            }
        }, "Pocket model setup").start();
        try {
            // Setting the field and processing its asynchronous callback share a monitor.
            synchronized (this) {
                voice = new TextToSpeech(app, status -> new Handler(Looper.getMainLooper()).post(() -> {
                    synchronized (PocketDevice.this) {
                        initialized = !closed && status == TextToSpeech.SUCCESS;
                    }
                }));
            }
        } catch (RuntimeException unavailable) {
            initialized = false;
        }
    }

    // null means preparing, empty means failed. Same-device package assets are the only input.
    public String modelPath() { return path; }

    private String install(Context app, String sha, long bytes) throws Exception {
        File folder = app.getNoBackupFilesDir();
        File model = new File(folder, "pocket-" + sha + ".gguf");
        if (model.isFile() && model.length() == bytes) return model.getAbsolutePath();
        File temp = File.createTempFile("pocket-", ".part", folder);
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            try (InputStream in = app.getAssets().open("Pocket/model.gguf");
                 FileOutputStream out = new FileOutputStream(temp)) {
                byte[] data = new byte[262144];
                int n;
                while ((n = in.read(data)) != -1) {
                    if (closed) return "";
                    digest.update(data, 0, n);
                    out.write(data, 0, n);
                }
            }
            StringBuilder actual = new StringBuilder();
            for (byte b : digest.digest()) actual.append(String.format(Locale.ROOT, "%02x", b & 255));
            if (temp.length() != bytes || !sha.contentEquals(actual) || !temp.renameTo(model)) return "";
            return model.getAbsolutePath();
        } finally {
            if (temp.exists()) temp.delete();
        }
    }

    public synchronized boolean speak(String line, int index) {
        if (closed || !initialized || voice == null) return false;
        try {
            ArrayList<Voice> available = new ArrayList<>();
            Set<Voice> all = voice.getVoices();
            if (all == null) return false;
            for (Voice item : all) {
                if (item.isNetworkConnectionRequired() || !"en".equals(item.getLocale().getLanguage())) continue;
                Set<String> features = item.getFeatures();
                if (features == null || !features.contains(TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED))
                    available.add(item);
            }
            if (available.isEmpty()) return false;
            available.sort(Comparator.comparing(Voice::getName));
            Voice selected = available.get(index % available.size());
            if (voice.setVoice(selected) != TextToSpeech.SUCCESS || !selected.equals(voice.getVoice())) return false;
            return voice.speak(line, TextToSpeech.QUEUE_ADD, null, "pocket-" + (++sequence)) == TextToSpeech.SUCCESS;
        } catch (RuntimeException unavailable) {
            return false;
        }
    }

    public synchronized void stop() {
        if (voice != null) voice.stop();
    }

    public synchronized void close() {
        closed = true;
        if (voice != null) {
            voice.stop();
            voice.shutdown();
            voice = null;
        }
    }
}
