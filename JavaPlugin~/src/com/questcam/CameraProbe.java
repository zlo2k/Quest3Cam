package com.questcam;

import android.content.Context;
import android.graphics.ImageFormat;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.util.Log;
import android.util.Size;

/**
 * Diagnostics for the native Camera2 access path: which cameras exist, whether Meta vendor
 * tags are readable from the SDK layer, and which YUV sizes the app may actually use.
 */
public final class CameraProbe {
    private static final String TAG = "QuestCamProbe";

    private CameraProbe() {
    }

    public static String probe(Context ctx) {
        StringBuilder sb = new StringBuilder("{\"cameras\":[");
        try {
            CameraManager manager = (CameraManager) ctx.getSystemService(Context.CAMERA_SERVICE);
            String[] ids = manager.getCameraIdList();
            for (int i = 0; i < ids.length; i++) {
                String id = ids[i];
                if (i > 0) sb.append(',');
                sb.append("{\"id\":\"").append(id).append('"');
                try {
                    CameraCharacteristics c = manager.getCameraCharacteristics(id);
                    Integer facing = c.get(CameraCharacteristics.LENS_FACING);
                    Integer orientation = c.get(CameraCharacteristics.SENSOR_ORIENTATION);
                    sb.append(",\"facing\":").append(facing == null ? -1 : facing);
                    sb.append(",\"orientation\":").append(orientation == null ? -1 : orientation);

                    sb.append(",\"vendorSource\":").append(vendorTag(c, "com.meta.extra_metadata.camera_source"));
                    sb.append(",\"vendorPosition\":").append(vendorTag(c, "com.meta.extra_metadata.position"));

                    StreamConfigurationMap map = c.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
                    if (map != null) {
                        sb.append(",\"yuvSizes\":");
                        appendSizes(sb, map.getOutputSizes(ImageFormat.YUV_420_888));
                        sb.append(",\"privateSizes\":");
                        appendSizes(sb, map.getOutputSizes(ImageFormat.PRIVATE));
                        sb.append(",\"has1728\":");
                        sb.append(contains1728(map.getOutputSizes(ImageFormat.YUV_420_888)));
                    }
                } catch (Throwable t) {
                    sb.append(",\"error\":\"").append(escape(describe(t))).append('"');
                }
                sb.append('}');
            }
        } catch (Throwable t) {
            sb.append("{\"error\":\"").append(escape(describe(t))).append("\"}");
        }
        sb.append("]}");
        String json = sb.toString();
        Log.i(TAG, json);
        return json;
    }

    private static String describe(Throwable t) {
        return t.getClass().getSimpleName() + ": " + t.getMessage();
    }

    private static String escape(String s) {
        return s == null ? "" : s.replace("\\", "\\\\").replace("\"", "\\\"");
    }

    private static String vendorTag(CameraCharacteristics c, String name) {
        try {
            CameraCharacteristics.Key<Integer> key =
                    new CameraCharacteristics.Key<>(name, Integer.class);
            Integer value = c.get(key);
            return value == null ? "null" : String.valueOf(value);
        } catch (Throwable t) {
            return "\"ERR:" + escape(describe(t)) + "\"";
        }
    }

    private static void appendSizes(StringBuilder sb, Size[] sizes) {
        sb.append('[');
        if (sizes != null) {
            for (int i = 0; i < sizes.length; i++) {
                if (i > 0) sb.append(',');
                sb.append('"').append(sizes[i].getWidth()).append('x').append(sizes[i].getHeight()).append('"');
            }
        }
        sb.append(']');
    }

    private static boolean contains1728(Size[] sizes) {
        if (sizes == null) return false;
        for (Size s : sizes) {
            if (s.getWidth() >= 1728 && s.getHeight() >= 1728) return true;
        }
        return false;
    }
}
