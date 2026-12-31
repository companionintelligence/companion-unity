// Companion Keystore: where a Companion app keeps its sign-in tokens on Android (Quest, PICO, the Aura, phones).
//
// PlayerPrefs is SharedPreferences on Android: plain text in the app's private storage, which Android's backup carries off
// the device unless the app opts out. Core's sign-in store keeps each session (the bearer token, a CI Portal sign-in's
// refresh token, the account's email and name) here instead (Runtime/Shared/Auth/KeychainSignInStore.cs, through
// AndroidKeystore.cs), as one entry per app and server origin:
//   - the key: one AES-256 key in AndroidKeyStore under the alias companion-sign-in, made at the first write. It never
//     leaves the Keystore (the device's TEE where it has one), it is not in any backup, and Android deletes it with the app.
//   - the entry: the value sealed with AES/GCM/NoPadding, a fresh IV from the Keystore at every write, and the account as
//     additional authenticated data, so an entry put under another account's name does not open. It is a file named by
//     the account's SHA-256 in noBackupFilesDir/companion-sign-in/: app-private, and left out of backups and
//     device-to-device transfers. A device without the key could not open it anyway.
// A setting that is a secret, such as a speech server's token, is an entry too, under its PlayerPrefs key
// (SecretSettings.cs).
//
// Each call answers with one string: "+" done, "=" and the value read, "-" nothing kept, "!" and the problem when it was
// refused. A problem names the exception and its message, never the value. Core calls it through JNI on Unity's main
// thread (Runtime/Auth/AndroidKeystorePlugin.cs), with the app's context first. Every product's Android build compiles it
// (no define constraint: every product signs in); the builder fails an APK whose dex lacks this class.
package com.companionintelligence.core;

import android.content.Context;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;

import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.Key;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.util.LinkedHashSet;
import java.util.Set;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

public final class CompanionKeystore {
    static final String KEYSTORE = "AndroidKeyStore";
    static final String ALIAS = "companion-sign-in";
    static final String FOLDER = "companion-sign-in";
    static final String TRANSFORMATION = "AES/GCM/NoPadding";
    static final int TAG_BITS = 128;
    // The entry file's layout: this byte, the account (DataOutputStream.writeUTF), the IV's length (one byte) and the IV,
    // then the sealed value's length (an int) and the sealed value, its GCM tag at the end.
    static final int FORMAT = 1;
    static final String ENTRY = ".entry";
    static final String WRITING = ".writing";
    // Unity keeps PlayerPrefs in the SharedPreferences file <package name>.v2.playerprefs.
    static final String PLAYER_PREFS = ".v2.playerprefs";
    static final String SESSION_START = "Companion.Account.";
    static final String SESSION_END = ".Session";
    static final int MAX_SEALED = 1 << 20;

    static final String DONE = "+";
    static final String VALUE = "=";
    static final String NOTHING = "-";
    static final String REFUSED = "!";

    private CompanionKeystore() {
    }

    /** "=" and the value kept under account, "-" when nothing is, or "!" and why it could not be read. */
    public static synchronized String read(Context context, String account) {
        if (context == null || isEmpty(account)) return REFUSED + "no context or no account";
        try {
            File file = entryFile(context, account);
            if (!file.isFile()) return NOTHING;
            Entry entry = Entry.read(file);
            if (!account.equals(entry.account)) return REFUSED + "the entry under that name is another account's";
            SecretKey key = key(false);
            if (key == null) return REFUSED + "the Android Keystore no longer has the key the entry was sealed with";
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.DECRYPT_MODE, key, new GCMParameterSpec(TAG_BITS, entry.iv));
            cipher.updateAAD(account.getBytes(StandardCharsets.UTF_8));
            return VALUE + new String(cipher.doFinal(entry.sealed), StandardCharsets.UTF_8);
        } catch (Exception e) {
            return refused(e);
        }
    }

    /** Seals value under account, in place of anything there: "+", or "!" and why it was refused. */
    public static synchronized String write(Context context, String account, String value) {
        if (context == null || isEmpty(account) || value == null) return REFUSED + "no context, account or value";
        try {
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.ENCRYPT_MODE, key(true));
            byte[] iv = cipher.getIV();
            cipher.updateAAD(account.getBytes(StandardCharsets.UTF_8));
            byte[] sealed = cipher.doFinal(value.getBytes(StandardCharsets.UTF_8));
            new Entry(account, iv, sealed).write(folder(context), nameOf(account));
            return DONE;
        } catch (Exception e) {
            return refused(e);
        }
    }

    /** Deletes what is kept under account: "+", also when nothing was, or "!" and why it was refused. */
    public static synchronized String delete(Context context, String account) {
        if (context == null || isEmpty(account)) return REFUSED + "no context or no account";
        try {
            File file = entryFile(context, account);
            if (file.exists() && !file.delete()) return REFUSED + "couldn't delete the entry";
            return DONE;
        } catch (Exception e) {
            return refused(e);
        }
    }

    /**
     * Deletes what is kept under every account that starts with accountPrefix, and writes cut short: "+", also when there
     * was none, or "!" and why some are left. An entry that cannot be read is left alone, since its account is not known.
     */
    public static synchronized String deleteAll(Context context, String accountPrefix) {
        if (context == null || isEmpty(accountPrefix)) return REFUSED + "no context or no account prefix";
        try {
            File[] files = folder(context).listFiles();
            if (files == null) return DONE;
            int left = 0;
            for (File file : files) {
                String name = file.getName();
                boolean delete = name.endsWith(WRITING);
                if (name.endsWith(ENTRY)) {
                    try {
                        delete = Entry.read(file).account.startsWith(accountPrefix);
                    } catch (IOException unreadable) {
                        delete = false;
                    }
                }
                if (delete && !file.delete()) left++;
            }
            return left == 0 ? DONE : REFUSED + "couldn't delete " + left + (left == 1 ? " entry" : " entries");
        } catch (Exception e) {
            return refused(e);
        }
    }

    /**
     * "=" and the keys of the sign-in sessions in Unity's PlayerPrefs (Companion.Account.*.Session), one per line, or "!" and
     * why they could not be listed; Unity's PlayerPrefs cannot list its keys. Each key is given as it is in the file and
     * URL-decoded, as Unity may keep it encoded: core moves only a key its sign-in store would write.
     */
    public static synchronized String sessionKeysInPlayerPrefs(Context context) {
        if (context == null) return REFUSED + "no context";
        try {
            Set<String> keys = new LinkedHashSet<String>();
            for (String key : context.getSharedPreferences(context.getPackageName() + PLAYER_PREFS, Context.MODE_PRIVATE).getAll().keySet()) {
                addSessionKey(keys, key);
                try {
                    addSessionKey(keys, URLDecoder.decode(key, "UTF-8"));
                } catch (Exception notEncoded) {
                    // Kept as it is.
                }
            }
            StringBuilder reply = new StringBuilder(VALUE);
            for (String key : keys) {
                if (reply.length() > VALUE.length()) reply.append('\n');
                reply.append(key);
            }
            return reply.toString();
        } catch (Exception e) {
            return refused(e);
        }
    }

    private static void addSessionKey(Set<String> keys, String key) {
        if (key != null && key.startsWith(SESSION_START) && key.endsWith(SESSION_END) && key.indexOf('\n') < 0) keys.add(key);
    }

    // The key sessions are sealed with; made when make is true and there is none, else null.
    private static SecretKey key(boolean make) throws GeneralSecurityException, IOException {
        KeyStore keyStore = KeyStore.getInstance(KEYSTORE);
        keyStore.load(null);
        Key key = keyStore.getKey(ALIAS, null);
        if (key instanceof SecretKey) return (SecretKey) key;
        if (!make) return null;
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE);
        generator.init(new KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
        return generator.generateKey();
    }

    private static File folder(Context context) {
        return new File(context.getNoBackupFilesDir(), FOLDER);
    }

    private static File entryFile(Context context, String account) throws GeneralSecurityException {
        return new File(folder(context), nameOf(account) + ENTRY);
    }

    // The account's SHA-256 in hex: a file name of fixed length, whatever the server's address.
    private static String nameOf(String account) throws GeneralSecurityException {
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(account.getBytes(StandardCharsets.UTF_8));
        StringBuilder name = new StringBuilder(digest.length * 2);
        for (byte b : digest) name.append(Character.forDigit((b >> 4) & 0xf, 16)).append(Character.forDigit(b & 0xf, 16));
        return name.toString();
    }

    private static boolean isEmpty(String text) {
        return text == null || text.isEmpty();
    }

    // The exception's type and message, and its cause's: the Keystore's own error is usually the cause. Never the value.
    private static String refused(Exception e) {
        StringBuilder problem = new StringBuilder(describe(e));
        Throwable cause = e.getCause();
        if (cause != null && cause != e) problem.append(" (").append(describe(cause)).append(')');
        String text = problem.toString().replace('\n', ' ');
        return REFUSED + (text.length() > 300 ? text.substring(0, 300) : text);
    }

    private static String describe(Throwable e) {
        String message = e.getMessage();
        return e.getClass().getSimpleName() + (message == null || message.isEmpty() ? "" : ": " + message);
    }

    private static final class Entry {
        final String account;
        final byte[] iv;
        final byte[] sealed;

        Entry(String account, byte[] iv, byte[] sealed) {
            this.account = account;
            this.iv = iv;
            this.sealed = sealed;
        }

        static Entry read(File file) throws IOException {
            DataInputStream in = new DataInputStream(new FileInputStream(file));
            try {
                int format = in.readUnsignedByte();
                if (format != FORMAT) throw new IOException("an entry of format " + format + ", not " + FORMAT);
                String account = in.readUTF();
                byte[] iv = new byte[in.readUnsignedByte()];
                in.readFully(iv);
                int length = in.readInt();
                if (length <= 0 || length > MAX_SEALED) throw new IOException("an entry of " + length + " bytes");
                byte[] sealed = new byte[length];
                in.readFully(sealed);
                return new Entry(account, iv, sealed);
            } finally {
                in.close();
            }
        }

        // Written whole beside the entry, then renamed over it, so a write cut short never leaves half an entry.
        void write(File folder, String name) throws IOException {
            if (!folder.isDirectory() && !folder.mkdirs() && !folder.isDirectory()) throw new IOException("couldn't make " + FOLDER);
            if (iv.length > 255) throw new IOException("an IV of " + iv.length + " bytes");
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            DataOutputStream out = new DataOutputStream(bytes);
            out.writeByte(FORMAT);
            out.writeUTF(account);
            out.writeByte(iv.length);
            out.write(iv);
            out.writeInt(sealed.length);
            out.write(sealed);
            out.flush();
            File writing = new File(folder, name + WRITING);
            FileOutputStream file = new FileOutputStream(writing);
            try {
                bytes.writeTo(file);
                file.getFD().sync();
            } finally {
                file.close();
            }
            if (!writing.renameTo(new File(folder, name + ENTRY))) {
                writing.delete();
                throw new IOException("couldn't put the entry in place");
            }
        }
    }
}
