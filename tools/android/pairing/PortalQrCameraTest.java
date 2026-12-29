package com.companionintelligence.pairing;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.qrcode.QRCodeWriter;
import java.nio.ByteBuffer;
import java.util.Objects;

/** Host-side regression test. Run with ZXing core and Android SDK stubs on the classpath. */
public final class PortalQrCameraTest {
    static final int WIDTH = 960, HEIGHT = 720, STRIDE = 1024;
    static final String ID = "2b372590-17b4-41ff-a713-6f53fec8828b";

    static void check(String value, String expected, int turns, boolean forScan) throws Exception {
        BitMatrix matrix = new QRCodeWriter().encode(value, BarcodeFormat.QR_CODE, 350, 350);
        for (int i = 0; i < turns; i++) matrix.rotate90();
        ByteBuffer buffer = ByteBuffer.allocate(STRIDE * HEIGHT + 8);
        buffer.position(8);
        for (int y = 0; y < HEIGHT; y++) {
            for (int x = 0; x < WIDTH; x++) {
                boolean inside = x >= 215 && x < 565 && y >= 150 && y < 500;
                buffer.put(8 + y * STRIDE + x, (byte) (inside && matrix.get(x - 215, y - 150) ? 25 : 226));
            }
        }
        if (!Objects.equals(expected, PortalQrCamera.decode(buffer, WIDTH, HEIGHT, STRIDE, forScan)))
            throw new AssertionError("QR validation failed");
    }

    public static void main(String[] args) throws Exception {
        for (boolean scan : new boolean[] {false, true}) {
            String prefix = scan ? "scan-pair:" : "compass-pair:";
            for (int i = 0; i < 4; i++) check(prefix + ID, ID, i, scan);
            check((scan ? "compass-pair:" : "scan-pair:") + ID, "other", 0, scan);
            check("https://example.org/" + prefix + ID, null, 0, scan);
            check(prefix + ID + "?foo=bar", null, 0, scan);
            check(prefix + "00000000-0000-0000-0000-000000000000", null, 0, scan);
            check("WDJB-MJHT", null, 0, scan);
        }
        System.out.println("18 QR frame checks passed");
    }
}
