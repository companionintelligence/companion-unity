// Run with a local JDK 17+ source launcher. Check every payload entry, including those under META-INF.
import java.io.OutputStream;
import java.nio.file.Path;
import java.security.MessageDigest;
import java.security.cert.X509Certificate;
import java.util.HexFormat;
import java.util.jar.JarFile;

class JuneBundleSigner {
    public static void main(String[] args) throws Exception {
        int checked = 0;
        try (var jar = new JarFile(Path.of(args[0]).toFile(), true)) {
            var entries = jar.entries();
            while (entries.hasMoreElements()) {
                var entry = entries.nextElement();
                if (entry.isDirectory() || entry.getName().matches("(?i)META-INF/(MANIFEST\\.MF|[^/]+\\.(SF|RSA|DSA|EC))")) continue;
                try (var input = jar.getInputStream(entry)) {
                    input.transferTo(OutputStream.nullOutputStream()); // triggers JAR verification
                }
                var signers = entry.getCodeSigners();
                if (signers == null || signers.length != 1) throw new SecurityException("Unsigned or multiple signers");
                var cert = (X509Certificate) signers[0].getSignerCertPath().getCertificates().get(0);
                cert.checkValidity();
                String digest = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(cert.getEncoded()));
                if (!digest.equals(args[1]) || cert.getSubjectX500Principal().getName().contains("Android Debug"))
                    throw new SecurityException("Unexpected bundle signer");
                checked++;
            }
        }
        if (checked == 0) throw new SecurityException("No signed content");
    }
}
