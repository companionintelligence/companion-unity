package computer.ci.avatar;

import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.res.AssetFileDescriptor;
import android.content.res.AssetManager;
import android.system.Os;
import android.os.ParcelFileDescriptor;
import java.io.*;
import java.security.MessageDigest;
import java.util.Locale;

// Owned by one Unity PocketAvatarClient. Speech is bundled and needs no OS service.
public final class PocketDevice {
    private static final String MODEL = "Pocket/model.gguf";
    private volatile String path;
    private volatile boolean closed;

    public PocketDevice(Context context, String sha, long bytes) {
        Context app = context.getApplicationContext();
        new Thread(() -> {
            try {
                path = install(app, sha, bytes);
            } catch (Exception failure) {
                path = "";
            }
        }, "Pocket model setup").start();
    }

    // null means preparing, empty means failed. Only trust a signed APK owned by this app.
    public String modelPath() { return path; }

    static boolean appArchive(String file, String base, String[] splits) {
        if (file == null || !file.endsWith(".apk")) return false;
        if (file.equals(base)) return true;
        if (splits != null) for (String split : splits) if (file.equals(split)) return true;
        return false;
    }

    // An Android host may opt in after offline mode has explicitly been chosen,
    // before creating Unity's first scene. No service, provider or automatic start.
    public static void prepare(Context context, int threads) {
        prepare(context, threads, 0);
    }

    // Select only a persona from the packaged catalog. Never accept a user
    // prompt, question or conversation on the speculative launch path.
    public static void prepare(Context context, int threads, int portrait) {
        prepare(context, threads, portrait, 0);
    }

    // Experimental scheduling control for hosts with a measured startup
    // bottleneck. Never sleep on the activity or on the model worker.
    public static void prepare(Context context, int threads, int portrait, int speechDelayMs) {
        if (threads < 1 || threads > 3) throw new IllegalArgumentException("threads");
        Context app = context.getApplicationContext();
        new Thread(() -> {
            prepareRecognition(app, speechDelayMs);
            String source = direct(app, 229313568L);
            if (source == null) return; // The normal streaming copy handles this case.
            try {
                System.loadLibrary("pocket_launch");
                preloadGuide(source, threads, launchPrompt(app.getAssets(), portrait));
            } catch (UnsatisfiedLinkError ignored) {
                // Compatible with older packs. Unity still has its usual open path.
            }
        }, "Pocket model launch").start();
    }

    // Launchers may opt in for a measured local-mode startup. No automatic startup,
    // input from an Intent, change to normal prepare(), or fallback copy.
    public static void prepareWithReadAhead(Context context, int threads, int portrait) {
        if (threads < 1 || threads > 3) throw new IllegalArgumentException("threads");
        Context app = context.getApplicationContext();
        new Thread(() -> {
            try {
                System.loadLibrary("pocket_launch");
                String libs = app.getApplicationInfo().nativeLibraryDir;
                if (libs != null) {
                    hintFile(new File(libs, "libunity.so"), true);
                    hintFile(new File(libs, "libil2cpp.so"), true);
                }
                try (AssetFileDescriptor fd = app.getAssets().openFd(
                        "bin/Data/Managed/Metadata/global-metadata.dat")) {
                    advisePages(fd.getParcelFileDescriptor().getFd(), fd.getStartOffset(), fd.getLength(), false);
                } catch (IOException compressedOrMissing) { /* Ordinary Unity asset reads. */ }

                // Only hint known large files in the already-installed English speech pack.
                // No unpack, decoder construction, directory scan or reads of speech history.
                Class.forName("computer.ci.avatar.OfflineEar", false, app.getClassLoader());
                File dir = new File(app.getNoBackupFilesDir(),
                        "ears-v2-30f26242c4eb449f948e42cb302dd7a686cb29a3423a8367f99ff41780942498");
                if (dir.isDirectory()) {
                    for (String name : new String[]{"am/final.mdl", "graph/HCLr.fst",
                            "graph/Gr.fst", "ivector/final.ie", "ivector/final.dubm"})
                        hintFile(new File(dir, name), false);
                }
            } catch (ClassNotFoundException | LinkageError | SecurityException unavailable) {
                // Older native or speech packs need no special handling.
            }
        }, "Pocket launch hints").start();
        prepare(app, threads, portrait);
    }

    private static native void advisePages(int fd, long offset, long bytes, boolean engine);

    private static void hintFile(File file, boolean engine) {
        try {
            if (!file.isFile() || !file.getCanonicalFile().equals(file.getAbsoluteFile())) return;
            try (ParcelFileDescriptor fd = ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY)) {
                long bytes = fd.getStatSize();
                if (engine) bytes = Math.min(bytes, 24L * 1024 * 1024);
                if (bytes >= 128 * 1024) advisePages(fd.getFd(), 0, bytes, engine);
            }
        } catch (IOException | SecurityException unsupported) { /* Hints are optional. */ }
    }

    private static byte[] launchPrompt(AssetManager assets, int portrait) {
        if (portrait < 0) return null;
        try (BufferedReader input = new BufferedReader(new InputStreamReader(
                assets.open("Pocket/launch.txt"), java.nio.charset.StandardCharsets.US_ASCII))) {
            String line;
            while ((line = input.readLine()) != null) {
                if (portrait-- == 0) return java.util.Base64.getDecoder().decode(line);
            }
        } catch (IOException | IllegalArgumentException ignored) {
            // Older or incomplete packs still support model-only preparation.
        }
        return null;
    }

    private static native void preloadGuide(String source, int threads, byte[] prompt);

    // The speech pack is optional. stage.py preserves the full OfflineEar
    // API when included. Never wait for its model on the Unity thread.
    static void prepareRecognition(Context app, int delayMs) {
        try {
            Class<?> ear = Class.forName("computer.ci.avatar.OfflineEar");
            if (delayMs > 0) {
                try {
                    ear.getMethod("prepare", Context.class, int.class)
                            .invoke(null, app, Math.min(delayMs, 350));
                    return;
                } catch (NoSuchMethodException olderPack) {
                    // Older packs only expose immediate preparation.
                }
            }
            ear.getMethod("prepare", Context.class).invoke(null, app);
        } catch (ReflectiveOperationException | LinkageError | SecurityException unavailable) {
            // No speech pack or an older implementation. Keep lazy loading.
        }
    }

    private static String direct(Context app, long bytes) {
        // The model hash is checked before packaging. Keep APK integrity protection and
        // let the native worker read this entry in place, including split APKs.
        try (AssetFileDescriptor asset = app.getAssets().openFd(MODEL)) {
            int fd = asset.getParcelFileDescriptor().getFd();
            String file = Os.readlink("/proc/self/fd/" + fd);
            ApplicationInfo info = app.getApplicationInfo();
            long offset = asset.getStartOffset();
            if (appArchive(file, info.sourceDir, info.splitSourceDirs) && asset.getLength() == bytes &&
                    offset > 0 && offset <= new File(file).length() - bytes)
                return file + "@" + offset;
        } catch (Exception unavailable) {
            // Compressed assets or an inaccessible FD still work via the copy below.
        }
        return null;
    }

    private String install(Context app, String sha, long bytes) throws Exception {
        String source = direct(app, bytes);
        if (source != null) return source;
        File folder = app.getNoBackupFilesDir();
        File model = new File(folder, "pocket-" + sha + ".gguf");
        if (model.isFile() && model.length() == bytes) return model.getAbsolutePath();
        File temp = File.createTempFile("pocket-", ".part", folder);
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            try (InputStream in = app.getAssets().open(MODEL, AssetManager.ACCESS_STREAMING);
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
            if (closed || temp.length() != bytes || !sha.contentEquals(actual) || !temp.renameTo(model)) return "";
            return model.getAbsolutePath();
        } finally {
            if (temp.exists()) temp.delete();
        }
    }

    public void close() { closed = true; }
}
