package com.questcam;

import android.app.Activity;
import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.MediaStore;
import android.util.Log;

import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;

/**
 * Bridges to Android MediaStore and the system share sheet.
 *
 * <p>Every method takes the calling {@link Context} (Unity passes
 * {@code UnityPlayer.currentActivity}), returns a String (JSON, a content:// uri, an error
 * text or null) and never throws.
 */
public final class MediaStoreHelper {

    private static final String TAG = "QuestCamRecorder";

    private static final String VIDEO_RELATIVE_PATH = "Movies/QuestCam";
    private static final String IMAGE_RELATIVE_PATH = "Pictures/QuestCam";
    private static final int MAX_ITEMS = 500;
    private static final int THUMBNAIL_MAX_PX = 512;
    private static final int COPY_BUFFER_BYTES = 64 * 1024;

    private MediaStoreHelper() {
    }

    /* ================================================================================= */
    /* Publishing                                                                        */
    /* ================================================================================= */

    /**
     * Copies a file into MediaStore.Video.Media (Movies/QuestCam) using the IS_PENDING
     * flow and deletes the source file when the copy succeeded.
     *
     * @return the content:// uri, or null on failure
     */
    public static String publishVideo(Context ctx, String filePath, String displayName) {
        if (ctx == null || filePath == null) {
            Log.e(TAG, "publishVideo: null context or path");
            return null;
        }
        File source = new File(filePath);
        if (!source.isFile()) {
            Log.e(TAG, "publishVideo: source file missing: " + filePath);
            return null;
        }
        ContentResolver resolver = ctx.getContentResolver();
        Uri collection = MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        Uri item = null;
        try {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME,
                    buildDisplayName(displayName, "QuestCam_", ".mp4"));
            values.put(MediaStore.MediaColumns.MIME_TYPE, "video/mp4");
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, VIDEO_RELATIVE_PATH);
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);

            item = resolver.insert(collection, values);
            if (item == null) {
                Log.e(TAG, "publishVideo: MediaStore insert returned null");
                return null;
            }

            OutputStream out = resolver.openOutputStream(item);
            if (out == null) {
                throw new IllegalStateException("openOutputStream returned null");
            }
            InputStream in = null;
            try {
                in = new java.io.FileInputStream(source);
                copy(in, out);
                out.flush();
            } finally {
                closeQuietly(in);
                closeQuietly(out);
            }

            ContentValues done = new ContentValues();
            done.put(MediaStore.MediaColumns.IS_PENDING, 0);
            resolver.update(item, done, null, null);

            try {
                if (!source.delete()) {
                    Log.w(TAG, "publishVideo: could not delete source " + filePath);
                }
            } catch (Throwable t) {
                Log.w(TAG, "publishVideo: source delete failed: " + describe(t));
            }

            Log.i(TAG, "publishVideo: " + item);
            return item.toString();
        } catch (Throwable t) {
            Log.e(TAG, "publishVideo failed: " + describe(t), t);
            if (item != null) {
                try {
                    resolver.delete(item, null, null);
                } catch (Throwable ignored) {
                    // best effort cleanup
                }
            }
            return null;
        }
    }

    /**
     * Inserts JPEG bytes into MediaStore.Images.Media (Pictures/QuestCam).
     *
     * @return the content:// uri, or null on failure
     */
    public static String publishImage(Context ctx, byte[] jpeg, String displayName) {
        if (ctx == null || jpeg == null || jpeg.length == 0) {
            Log.e(TAG, "publishImage: null context or empty data");
            return null;
        }
        ContentResolver resolver = ctx.getContentResolver();
        Uri collection = MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        Uri item = null;
        try {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME,
                    buildDisplayName(displayName, "QuestCam_", ".jpg"));
            values.put(MediaStore.MediaColumns.MIME_TYPE, "image/jpeg");
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, IMAGE_RELATIVE_PATH);
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);

            item = resolver.insert(collection, values);
            if (item == null) {
                Log.e(TAG, "publishImage: MediaStore insert returned null");
                return null;
            }

            OutputStream out = resolver.openOutputStream(item);
            if (out == null) {
                throw new IllegalStateException("openOutputStream returned null");
            }
            try {
                out.write(jpeg);
                out.flush();
            } finally {
                closeQuietly(out);
            }

            ContentValues done = new ContentValues();
            done.put(MediaStore.MediaColumns.IS_PENDING, 0);
            resolver.update(item, done, null, null);

            Log.i(TAG, "publishImage: " + item);
            return item.toString();
        } catch (Throwable t) {
            Log.e(TAG, "publishImage failed: " + describe(t), t);
            if (item != null) {
                try {
                    resolver.delete(item, null, null);
                } catch (Throwable ignored) {
                    // best effort cleanup
                }
            }
            return null;
        }
    }

    /**
     * Streams the content of a content:// uri into a real file (used to pull a recording
     * back out of MediaStore, or to hand a file to a native player).
     *
     * @return "ok" or an error string
     */
    public static String copyToCache(Context ctx, String uri, String outPath) {
        if (ctx == null) {
            return "error: null context";
        }
        if (uri == null || uri.length() == 0) {
            return "error: null uri";
        }
        if (outPath == null || outPath.length() == 0) {
            return "error: null output path";
        }
        InputStream in = null;
        OutputStream out = null;
        try {
            in = ctx.getContentResolver().openInputStream(Uri.parse(uri));
            if (in == null) {
                return "error: openInputStream returned null";
            }
            File target = new File(outPath);
            File parent = target.getParentFile();
            if (parent != null && !parent.exists() && !parent.mkdirs()) {
                Log.w(TAG, "copyToCache: could not create " + parent.getAbsolutePath());
            }
            out = new FileOutputStream(target);
            copy(in, out);
            out.flush();
            return "ok";
        } catch (Throwable t) {
            Log.e(TAG, "copyToCache failed: " + describe(t), t);
            return "error: " + describe(t);
        } finally {
            closeQuietly(in);
            closeQuietly(out);
        }
    }

    /* ================================================================================= */
    /* Listing                                                                           */
    /* ================================================================================= */

    /**
     * Lists our own MediaStore folders, newest first, at most 500 entries.
     *
     * <p>JSON schema (one object per item, keys are case sensitive):
     * <pre>
     * {"uri":String,"name":String,"mime":String,"size":long,"dateAdded":long,
     *  "durationMs":long,"width":int,"height":int,"isVideo":boolean}
     * </pre>
     *
     * @return a JSON array string, or null on failure
     */
    public static String listMedia(Context ctx) {
        if (ctx == null) {
            return null;
        }
        try {
            List<MediaItem> items = new ArrayList<MediaItem>();
            collect(ctx, MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY),
                    true, items);
            collect(ctx, MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY),
                    false, items);

            Collections.sort(items, new Comparator<MediaItem>() {
                @Override
                public int compare(MediaItem a, MediaItem b) {
                    if (a.dateAdded != b.dateAdded) {
                        return a.dateAdded > b.dateAdded ? -1 : 1;
                    }
                    String an = a.name == null ? "" : a.name;
                    String bn = b.name == null ? "" : b.name;
                    return bn.compareTo(an);
                }
            });

            StringBuilder sb = new StringBuilder(256 + items.size() * 200);
            sb.append('[');
            int count = Math.min(items.size(), MAX_ITEMS);
            for (int i = 0; i < count; i++) {
                MediaItem item = items.get(i);
                if (i > 0) {
                    sb.append(',');
                }
                sb.append("{\"uri\":\"").append(escape(item.uri))
                        .append("\",\"name\":\"").append(escape(item.name))
                        .append("\",\"mime\":\"").append(escape(item.mime))
                        .append("\",\"size\":").append(item.size)
                        .append(",\"dateAdded\":").append(item.dateAdded)
                        .append(",\"durationMs\":").append(item.durationMs)
                        .append(",\"width\":").append(item.width)
                        .append(",\"height\":").append(item.height)
                        .append(",\"isVideo\":").append(item.isVideo)
                        .append('}');
            }
            sb.append(']');
            return sb.toString();
        } catch (Throwable t) {
            Log.e(TAG, "listMedia failed: " + describe(t), t);
            return null;
        }
    }

    private static void collect(Context ctx, Uri collection, boolean isVideo,
                                List<MediaItem> out) {
        ContentResolver resolver = ctx.getContentResolver();
        String relativePath = isVideo ? VIDEO_RELATIVE_PATH : IMAGE_RELATIVE_PATH;

        String[] projection = isVideo
                ? new String[]{
                    MediaStore.MediaColumns._ID,
                    MediaStore.MediaColumns.DISPLAY_NAME,
                    MediaStore.MediaColumns.MIME_TYPE,
                    MediaStore.MediaColumns.SIZE,
                    MediaStore.MediaColumns.DATE_ADDED,
                    MediaStore.MediaColumns.DURATION,
                    MediaStore.MediaColumns.WIDTH,
                    MediaStore.MediaColumns.HEIGHT}
                : new String[]{
                    MediaStore.MediaColumns._ID,
                    MediaStore.MediaColumns.DISPLAY_NAME,
                    MediaStore.MediaColumns.MIME_TYPE,
                    MediaStore.MediaColumns.SIZE,
                    MediaStore.MediaColumns.DATE_ADDED,
                    MediaStore.MediaColumns.WIDTH,
                    MediaStore.MediaColumns.HEIGHT};

        String selection = MediaStore.MediaColumns.RELATIVE_PATH + " LIKE ?";
        String[] args = new String[]{relativePath + "%"};

        Cursor cursor = null;
        try {
            cursor = queryWithFallback(resolver, collection, projection, selection, args,
                    MediaStore.MediaColumns.DATE_ADDED + " DESC");
            if (cursor == null) {
                return;
            }
            int idIdx = cursor.getColumnIndex(MediaStore.MediaColumns._ID);
            int nameIdx = cursor.getColumnIndex(MediaStore.MediaColumns.DISPLAY_NAME);
            int mimeIdx = cursor.getColumnIndex(MediaStore.MediaColumns.MIME_TYPE);
            int sizeIdx = cursor.getColumnIndex(MediaStore.MediaColumns.SIZE);
            int dateIdx = cursor.getColumnIndex(MediaStore.MediaColumns.DATE_ADDED);
            int durationIdx = cursor.getColumnIndex(MediaStore.MediaColumns.DURATION);
            int widthIdx = cursor.getColumnIndex(MediaStore.MediaColumns.WIDTH);
            int heightIdx = cursor.getColumnIndex(MediaStore.MediaColumns.HEIGHT);

            while (cursor.moveToNext() && out.size() < MAX_ITEMS) {
                if (idIdx < 0) {
                    break;
                }
                long id;
                try {
                    id = cursor.getLong(idIdx);
                } catch (Throwable t) {
                    continue;
                }
                MediaItem item = new MediaItem();
                item.uri = ContentUris.withAppendedId(collection, id).toString();
                item.name = readString(cursor, nameIdx);
                item.mime = readString(cursor, mimeIdx);
                if (item.mime == null || item.mime.length() == 0) {
                    item.mime = isVideo ? "video/mp4" : "image/jpeg";
                }
                item.size = readLong(cursor, sizeIdx);
                item.dateAdded = readLong(cursor, dateIdx);
                item.durationMs = readLong(cursor, durationIdx);
                item.width = (int) readLong(cursor, widthIdx);
                item.height = (int) readLong(cursor, heightIdx);
                item.isVideo = isVideo;
                out.add(item);
            }
        } catch (Throwable t) {
            Log.e(TAG, "listMedia(" + relativePath + ") failed: " + describe(t));
        } finally {
            if (cursor != null) {
                try {
                    cursor.close();
                } catch (Throwable ignored) {
                    // ignore
                }
            }
        }
    }

    /**
     * Some providers reject unknown columns (for instance DURATION on images on older
     * devices). Retry with progressively smaller projections instead of failing.
     */
    private static Cursor queryWithFallback(ContentResolver resolver, Uri collection,
                                            String[] projection, String selection,
                                            String[] args, String sortOrder) {
        try {
            return resolver.query(collection, projection, selection, args, sortOrder);
        } catch (Throwable t) {
            Log.w(TAG, "query with full projection failed: " + describe(t));
        }
        String[] reduced = new String[]{
                MediaStore.MediaColumns._ID,
                MediaStore.MediaColumns.DISPLAY_NAME,
                MediaStore.MediaColumns.MIME_TYPE,
                MediaStore.MediaColumns.SIZE,
                MediaStore.MediaColumns.DATE_ADDED};
        try {
            return resolver.query(collection, reduced, selection, args, sortOrder);
        } catch (Throwable t) {
            Log.w(TAG, "query with reduced projection failed: " + describe(t));
        }
        try {
            return resolver.query(collection, new String[]{MediaStore.MediaColumns._ID,
                    MediaStore.MediaColumns.DISPLAY_NAME}, selection, args, sortOrder);
        } catch (Throwable t) {
            Log.e(TAG, "query with minimal projection failed: " + describe(t));
            return null;
        }
    }

    /* ================================================================================= */
    /* Sharing / deleting                                                                */
    /* ================================================================================= */

    /**
     * Shows the system share sheet for a content:// uri, on the UI thread.
     *
     * @return null (always)
     */
    public static String share(final Context ctx, final String uri, final String mimeType,
                               final String title) {
        try {
            if (ctx == null || uri == null || uri.length() == 0) {
                Log.e(TAG, "share: null context or uri");
                return null;
            }
            final Uri parsed = Uri.parse(uri);
            final String type = (mimeType == null || mimeType.length() == 0)
                    ? guessMimeType(ctx, parsed) : mimeType;
            final String chooserTitle = (title == null || title.length() == 0)
                    ? "Share" : title;

            Runnable action = new Runnable() {
                @Override
                public void run() {
                    try {
                        Intent send = new Intent(Intent.ACTION_SEND);
                        send.setType(type == null || type.length() == 0 ? "*/*" : type);
                        send.putExtra(Intent.EXTRA_STREAM, parsed);
                        send.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                        Intent chooser = Intent.createChooser(send, chooserTitle);
                        if (!(ctx instanceof Activity)) {
                            chooser.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                        }
                        ctx.startActivity(chooser);
                    } catch (Throwable t) {
                        Log.e(TAG, "share: startActivity failed: " + describe(t), t);
                    }
                }
            };

            if (ctx instanceof Activity) {
                ((Activity) ctx).runOnUiThread(action);
            } else {
                new Handler(Looper.getMainLooper()).post(action);
            }
            return null;
        } catch (Throwable t) {
            Log.e(TAG, "share failed: " + describe(t), t);
            return null;
        }
    }

    /**
     * Deletes a MediaStore entry.
     *
     * @return "ok" or an error string
     */
    public static String deleteMedia(Context ctx, String uri) {
        try {
            if (ctx == null || uri == null || uri.length() == 0) {
                return "error: null context or uri";
            }
            int rows = ctx.getContentResolver().delete(Uri.parse(uri), null, null);
            if (rows <= 0) {
                return "error: nothing deleted";
            }
            return "ok";
        } catch (Throwable t) {
            Log.e(TAG, "deleteMedia failed: " + describe(t), t);
            return "error: " + describe(t);
        }
    }

    /* ================================================================================= */
    /* Thumbnails                                                                        */
    /* ================================================================================= */

    /**
     * Writes a JPEG thumbnail for a video or image MediaStore entry.
     *
     * @param frameTimeUs frame position for videos (OPTION_CLOSEST_SYNC); ignored for images
     * @return "ok" or an error string
     */
    public static String createThumbnail(Context ctx, String uri, String outJpegPath,
                                         long frameTimeUs) {
        if (ctx == null || uri == null || outJpegPath == null) {
            return "error: null argument";
        }
        Bitmap bitmap = null;
        try {
            Uri parsed = Uri.parse(uri);
            ContentResolver resolver = ctx.getContentResolver();

            String type = null;
            try {
                type = resolver.getType(parsed);
            } catch (Throwable t) {
                Log.w(TAG, "getType failed: " + describe(t));
            }

            if (type != null && type.startsWith("image/")) {
                bitmap = decodeSampled(resolver, parsed, THUMBNAIL_MAX_PX);
            } else {
                bitmap = videoFrame(ctx, parsed, frameTimeUs);
                if (bitmap == null && (type == null || type.startsWith("image/"))) {
                    bitmap = decodeSampled(resolver, parsed, THUMBNAIL_MAX_PX);
                }
            }
            if (bitmap == null) {
                return "error: could not decode thumbnail source";
            }

            bitmap = scaleDown(bitmap, THUMBNAIL_MAX_PX);

            File outFile = new File(outJpegPath);
            File parent = outFile.getParentFile();
            if (parent != null && !parent.exists() && !parent.mkdirs()) {
                Log.w(TAG, "createThumbnail: could not create " + parent.getAbsolutePath());
            }
            FileOutputStream fos = null;
            try {
                fos = new FileOutputStream(outFile);
                if (!bitmap.compress(Bitmap.CompressFormat.JPEG, 80, fos)) {
                    return "error: JPEG compression failed";
                }
                fos.flush();
            } finally {
                closeQuietly(fos);
            }
            return "ok";
        } catch (Throwable t) {
            Log.e(TAG, "createThumbnail failed: " + describe(t), t);
            return "error: " + describe(t);
        } finally {
            if (bitmap != null) {
                try {
                    bitmap.recycle();
                } catch (Throwable ignored) {
                    // ignore
                }
            }
        }
    }

    private static Bitmap videoFrame(Context ctx, Uri uri, long frameTimeUs) {
        MediaMetadataRetriever retriever = new MediaMetadataRetriever();
        try {
            retriever.setDataSource(ctx, uri);
            long timeUs = frameTimeUs < 0L ? 0L : frameTimeUs;
            return retriever.getFrameAtTime(timeUs,
                    MediaMetadataRetriever.OPTION_CLOSEST_SYNC);
        } catch (Throwable t) {
            Log.w(TAG, "video frame extraction failed: " + describe(t));
            return null;
        } finally {
            try {
                retriever.release();
            } catch (Throwable ignored) {
                // ignore
            }
        }
    }

    private static Bitmap decodeSampled(ContentResolver resolver, Uri uri, int maxPx) {
        InputStream in = null;
        try {
            BitmapFactory.Options bounds = new BitmapFactory.Options();
            bounds.inJustDecodeBounds = true;
            in = resolver.openInputStream(uri);
            if (in == null) {
                return null;
            }
            BitmapFactory.decodeStream(in, null, bounds);
            closeQuietly(in);
            in = null;

            int sample = 1;
            int longest = Math.max(bounds.outWidth, bounds.outHeight);
            while (longest / sample > maxPx * 2 && sample < 16) {
                sample *= 2;
            }

            BitmapFactory.Options opts = new BitmapFactory.Options();
            opts.inSampleSize = sample;
            opts.inPreferredConfig = Bitmap.Config.ARGB_8888;
            in = resolver.openInputStream(uri);
            if (in == null) {
                return null;
            }
            return BitmapFactory.decodeStream(in, null, opts);
        } catch (Throwable t) {
            Log.w(TAG, "decodeSampled failed: " + describe(t));
            return null;
        } finally {
            closeQuietly(in);
        }
    }

    private static Bitmap scaleDown(Bitmap source, int maxPx) {
        int w = source.getWidth();
        int h = source.getHeight();
        int longest = Math.max(w, h);
        if (longest <= maxPx || longest <= 0) {
            return source;
        }
        float ratio = (float) maxPx / (float) longest;
        int nw = Math.max(1, Math.round(w * ratio));
        int nh = Math.max(1, Math.round(h * ratio));
        Bitmap scaled = Bitmap.createScaledBitmap(source, nw, nh, true);
        if (scaled != source) {
            // Caller recycles whatever it gets back; release the original here.
            source.recycle();
        }
        return scaled;
    }

    /* ================================================================================= */
    /* Misc                                                                              */
    /* ================================================================================= */

    /** Directory for temp recordings, e.g. /sdcard/Android/data/<pkg>/files */
    public static String getAppExternalDir(Context ctx) {
        try {
            if (ctx == null) {
                return null;
            }
            File dir = ctx.getExternalFilesDir(null);
            if (dir == null) {
                return null;
            }
            return dir.getAbsolutePath();
        } catch (Throwable t) {
            Log.e(TAG, "getAppExternalDir failed: " + describe(t));
            return null;
        }
    }

    /** JSON with model, sdk int and OS version. */
    /**
     * Mean luma of one decoded video frame, sampled sparsely. Used as an automated
     * "the recording is not a black frame" check.
     */
    public static String getVideoBrightness(Context ctx, String path, long frameTimeUs) {
        android.media.MediaMetadataRetriever retriever = new android.media.MediaMetadataRetriever();
        try {
            retriever.setDataSource(path);
            android.graphics.Bitmap bmp = retriever.getFrameAtTime(frameTimeUs,
                    android.media.MediaMetadataRetriever.OPTION_CLOSEST_SYNC);
            if (bmp == null) {
                return "null";
            }
            long sum = 0;
            int count = 0;
            for (int y = 0; y < bmp.getHeight(); y += 16) {
                for (int x = 0; x < bmp.getWidth(); x += 16) {
                    int pixel = bmp.getPixel(x, y);
                    int r = (pixel >> 16) & 0xFF;
                    int g = (pixel >> 8) & 0xFF;
                    int b = pixel & 0xFF;
                    sum += r * 299 + g * 587 + b * 114;
                    count++;
                }
            }
            double luma = count > 0 ? (sum / (1000.0 * count)) : 0.0;
            String result = String.format(java.util.Locale.US, "brightness=%.1f size=%dx%d",
                    luma, bmp.getWidth(), bmp.getHeight());
            bmp.recycle();
            return result;
        } catch (Throwable t) {
            return "error " + t.getClass().getSimpleName() + ": " + t.getMessage();
        } finally {
            try { retriever.release(); } catch (Throwable ignored) { }
        }
    }

    public static String getDeviceInfo() {
        try {
            StringBuilder sb = new StringBuilder(128);
            sb.append("{\"model\":\"").append(escape(Build.MODEL))
                    .append("\",\"sdkInt\":").append(Build.VERSION.SDK_INT)
                    .append(",\"osVersion\":\"").append(escape(Build.VERSION.RELEASE))
                    .append("\"}");
            return sb.toString();
        } catch (Throwable t) {
            Log.e(TAG, "getDeviceInfo failed: " + describe(t));
            return null;
        }
    }

    /* ================================================================================= */
    /* Helpers                                                                           */
    /* ================================================================================= */

    private static final class MediaItem {
        String uri;
        String name;
        String mime;
        long size;
        long dateAdded;
        long durationMs;
        int width;
        int height;
        boolean isVideo;
    }

    private static String readString(Cursor cursor, int index) {
        if (index < 0) {
            return null;
        }
        try {
            return cursor.isNull(index) ? null : cursor.getString(index);
        } catch (Throwable t) {
            return null;
        }
    }

    private static long readLong(Cursor cursor, int index) {
        if (index < 0) {
            return 0L;
        }
        try {
            return cursor.isNull(index) ? 0L : cursor.getLong(index);
        } catch (Throwable t) {
            return 0L;
        }
    }

    private static String guessMimeType(Context ctx, Uri uri) {
        try {
            String type = ctx.getContentResolver().getType(uri);
            if (type != null && type.length() > 0) {
                return type;
            }
        } catch (Throwable t) {
            Log.w(TAG, "getType failed: " + describe(t));
        }
        String path = uri.getLastPathSegment();
        if (path != null) {
            String lower = path.toLowerCase();
            if (lower.endsWith(".mp4") || lower.endsWith(".m4v")) {
                return "video/mp4";
            }
            if (lower.endsWith(".jpg") || lower.endsWith(".jpeg")) {
                return "image/jpeg";
            }
            if (lower.endsWith(".png")) {
                return "image/png";
            }
        }
        return "video/mp4";
    }

    private static String buildDisplayName(String requested, String prefix, String extension) {
        String name = requested == null ? "" : requested.trim();
        if (name.length() == 0) {
            name = prefix + new java.text.SimpleDateFormat("yyyyMMdd_HHmmss",
                    java.util.Locale.US).format(new java.util.Date());
        }
        String lower = name.toLowerCase();
        if (!lower.endsWith(extension)) {
            name = name + extension;
        }
        return name;
    }

    private static void copy(InputStream in, OutputStream out) throws java.io.IOException {
        byte[] buffer = new byte[COPY_BUFFER_BYTES];
        int read;
        while ((read = in.read(buffer)) > 0) {
            out.write(buffer, 0, read);
        }
    }

    private static void closeQuietly(java.io.Closeable closeable) {
        if (closeable == null) {
            return;
        }
        try {
            closeable.close();
        } catch (Throwable t) {
            // ignore
        }
    }

    /** Minimal JSON string escaping: quotes, backslashes and control characters. */
    private static String escape(String value) {
        if (value == null) {
            return "";
        }
        StringBuilder sb = new StringBuilder(value.length() + 16);
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '"':
                    sb.append("\\\"");
                    break;
                case '\\':
                    sb.append("\\\\");
                    break;
                case '\n':
                    sb.append("\\n");
                    break;
                case '\r':
                    sb.append("\\r");
                    break;
                case '\t':
                    sb.append("\\t");
                    break;
                case '\b':
                    sb.append("\\b");
                    break;
                case '\f':
                    sb.append("\\f");
                    break;
                default:
                    if (c < 0x20 || c == 0x7f) {
                        sb.append("\\u");
                        String hex = Integer.toHexString(c);
                        for (int pad = hex.length(); pad < 4; pad++) {
                            sb.append('0');
                        }
                        sb.append(hex);
                    } else {
                        sb.append(c);
                    }
                    break;
            }
        }
        return sb.toString();
    }

    private static String describe(Throwable t) {
        if (t == null) {
            return "unknown error";
        }
        String message = t.getMessage();
        return (message == null || message.length() == 0)
                ? t.getClass().getSimpleName()
                : t.getClass().getSimpleName() + ": " + message;
    }
}
