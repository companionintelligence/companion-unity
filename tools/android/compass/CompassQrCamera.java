package com.companionintelligence.compass;

import android.app.Activity;
import android.content.Context;
import android.graphics.ImageFormat;
import android.hardware.camera2.*;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.media.Image;
import android.media.ImageReader;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.SystemClock;
import android.util.Size;
import com.google.zxing.*;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import java.nio.ByteBuffer;
import java.util.Collections;
import java.util.regex.Pattern;

/** One opt-in scan. Only a typed pairing ticket or a fixed status may leave this class. */
public final class CompassQrCamera {
    private static final Pattern PAIR = Pattern.compile(
        "compass-pair:[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}");
    private static CompassQrCamera current;
    private final HandlerThread thread = new HandlerThread("CompassQR");
    private final Handler handler;
    private volatile String result = "waiting";
    private CameraDevice camera;
    private ImageReader reader;
    private long next;

    private CompassQrCamera() {
        thread.start();
        handler = new Handler(thread.getLooper());
    }

    public static synchronized void start(Activity activity, boolean quest) {
        stop();
        CompassQrCamera scan = new CompassQrCamera();
        current = scan;
        CameraManager manager = (CameraManager) activity.getSystemService(Context.CAMERA_SERVICE);
        scan.handler.post(() -> scan.open(manager, quest));
        scan.handler.postDelayed(() -> scan.finish("timeout"), 30000);
    }

    public static synchronized String poll() {
        return current == null ? "unavailable" : current.result;
    }

    public static synchronized void stop() {
        CompassQrCamera scan = current;
        current = null;
        if (scan != null) scan.handler.post(() -> scan.finish("cancelled"));
    }

    // All camera state lives on the same worker as the frame callbacks.
    private void finish(String status) {
        if (!"waiting".equals(result)) return;
        result = status;
        if (camera != null) camera.close();
        if (reader != null) reader.close();
        thread.quitSafely();
    }

    private static boolean passthrough(CameraCharacteristics c) {
        for (CameraCharacteristics.Key<?> key : c.getKeys()) {
            if ("com.meta.extra_metadata.camera_source".equals(key.getName())) {
                Object source = c.get(key);
                if (source instanceof byte[]) return ((byte[]) source).length > 0 && ((byte[]) source)[0] == 0;
                return source instanceof Number && ((Number) source).intValue() == 0;
            }
        }
        return false;
    }

    @android.annotation.SuppressLint("MissingPermission") // Unity requests the target-specific permission on tap.
    private void open(CameraManager manager, boolean quest) {
        try {
            String selected = null;
            Size size = null;
            int best = Integer.MAX_VALUE;
            for (String id : manager.getCameraIdList()) {
                CameraCharacteristics c = manager.getCameraCharacteristics(id);
                if (quest && !passthrough(c)) continue;
                StreamConfigurationMap map = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
                Size[] sizes = map == null ? null : map.getOutputSizes(ImageFormat.YUV_420_888);
                if (sizes == null) continue;
                for (Size s : sizes) {
                    if (s.getHeight() < 480 || s.getWidth() < 640 || s.getWidth() > 2560) continue;
                    int score = Math.abs(1280 - s.getWidth()) + Math.abs(960 - s.getHeight());
                    if (CameraCharacteristics.LENS_FACING_FRONT == c.get(CameraCharacteristics.LENS_FACING)) score += 2000;
                    if (score < best) { best = score; selected = id; size = s; }
                }
            }
            if (size == null) { finish("unavailable"); return; }
            reader = ImageReader.newInstance(size.getWidth(), size.getHeight(), ImageFormat.YUV_420_888, 3);
            reader.setOnImageAvailableListener(this::frame, handler);
            manager.openCamera(selected, new CameraDevice.StateCallback() {
                @Override public void onDisconnected(CameraDevice device) { device.close(); finish("unavailable"); }
                @Override public void onError(CameraDevice device, int error) { device.close(); finish("unavailable"); }
                @Override public void onOpened(CameraDevice device) {
                    if (!"waiting".equals(result)) { device.close(); return; }
                    camera = device;
                    try {
                        CaptureRequest.Builder request = device.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW);
                        request.addTarget(reader.getSurface());
                        device.createCaptureSession(Collections.singletonList(reader.getSurface()),
                            new CameraCaptureSession.StateCallback() {
                                @Override public void onConfigureFailed(CameraCaptureSession session) { finish("unavailable"); }
                                @Override public void onConfigured(CameraCaptureSession session) {
                                    if (!"waiting".equals(result)) { session.close(); return; }
                                    try { session.setRepeatingRequest(request.build(), null, handler); }
                                    catch (CameraAccessException | RuntimeException e) { finish("unavailable"); }
                                }
                            }, handler);
                    } catch (CameraAccessException | RuntimeException e) { finish("unavailable"); }
                }
            }, handler);
        } catch (CameraAccessException | RuntimeException e) { finish("unavailable"); }
    }

    private void frame(ImageReader source) {
        if (!"waiting".equals(result)) return;
        String ticket;
        try (Image image = source.acquireLatestImage()) {
            long now = SystemClock.elapsedRealtime();
            if (image == null || now < next) return;
            next = now + 170;
            Image.Plane y = image.getPlanes()[0];
            ticket = decode(y.getBuffer(), image.getWidth(), image.getHeight(), y.getRowStride());
        } catch (RuntimeException e) { finish("unavailable"); return; }
        if (ticket != null) finish(ticket);
    }

    static String decode(ByteBuffer buffer, int width, int height, int stride) {
        byte[] pixels = new byte[width * height];
        int start = buffer.position();
        for (int row = 0; row < height; row++) {
            buffer.position(start + row * stride);
            buffer.get(pixels, row * width, width);
        }
        LuminanceSource y = new PlanarYUVLuminanceSource(pixels, width, height, 0, 0, width, height, false);
        try {
            String text = new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(y))).getText();
            return PAIR.matcher(text).matches() ? text.substring("compass-pair:".length()) : null;
        } catch (ReaderException ignored) { return null; }
    }
}
