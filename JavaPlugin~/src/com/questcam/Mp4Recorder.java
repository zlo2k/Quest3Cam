package com.questcam;

import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.AudioTimestamp;
import android.media.Image;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import android.media.MediaMuxer;
import android.view.Surface;
import android.media.MediaRecorder;
import android.os.Build;
import android.os.Bundle;
import android.util.Log;

import java.nio.ByteBuffer;
import java.util.concurrent.ArrayBlockingQueue;

/**
 * Stereo (or mono) H.264/H.265 + AAC recorder writing an MP4 file, intended to be
 * driven from Unity through AndroidJavaObject.
 *
 * <p>Threading model:
 * <ul>
 *   <li>{@link #pushVideo} runs on the caller (Unity) thread and only copies bytes into a
 *       pooled buffer and enqueues it. It never blocks on the codec.</li>
 *   <li>A dedicated encoder thread owns the video MediaCodec and feeds/fills it.</li>
 *   <li>An optional audio thread owns the AudioRecord + AAC MediaCodec.</li>
 *   <li>A single lock serialises all MediaMuxer calls (MediaMuxer is not documented as
 *       thread safe, and both tracks write to the same muxer).</li>
 * </ul>
 *
 * <p>Input format: NV12 (Y plane top-row-first, then interleaved Cb/Cr), no padding,
 * {@code width*height*3/2} bytes, limited range. The recorder never rescales or
 * colour-converts.
 *
 * <p>Timestamps: {@code ptsUs} is a caller supplied monotonic microsecond clock starting
 * near 0 for the first frame. It is passed to the muxer unchanged. Audio is timestamped on
 * the same clock using {@code System.nanoTime()/1000} captured in {@link #start} as origin.
 */
public final class Mp4Recorder {

    private static final String TAG = "QuestCamRecorder";

    /* --- tuning constants ------------------------------------------------------------ */

    /** Number of pooled, reusable NV12 staging buffers. */
    private static final int POOL_SIZE = 4;
    /** Bounded hand-off queue between the Unity thread and the encoder thread. */
    private static final int QUEUE_CAPACITY = 3;
    /** dequeueInputBuffer / dequeueOutputBuffer timeouts, microseconds. */
    private static final int VIDEO_TIMEOUT_US = 5000;
    private static final int AUDIO_TIMEOUT_US = 5000;
    /** If the audio track has not materialised within this window, go video-only. */
    private static final long AUDIO_TRACK_GRACE_MS = 3000L;

    private static final String MIME_HEVC = "video/hevc";
    private static final String MIME_AVC = "video/avc";
    private static final String MIME_AAC = "audio/mp4a-latm";

    /* --- lifecycle ------------------------------------------------------------------- */

    private final Object lifecycleLock = new Object();
    /** Guards every MediaMuxer call, the track indices and the "started" flag. */
    private final Object muxerLock = new Object();

    /** Pool of NV12 staging buffers (free list). */
    private final ArrayBlockingQueue<byte[]> bufferPool = new ArrayBlockingQueue<byte[]>(POOL_SIZE);
    /** Frames ready for the encoder thread. */
    private final ArrayBlockingQueue<Frame> queue = new ArrayBlockingQueue<Frame>(QUEUE_CAPACITY);

    /* --- configuration --------------------------------------------------------------- */

    private int width;
    private int height;
    private int fps;
    private int bitRate;
    private int frameSize;
    private String mime = MIME_AVC;
    private String requestedCodec = "h264";
    private String encoderName;
    private int colorFormat;
    private boolean flexibleInput;

    private int audioSampleRate = 48000;
    private int audioChannels = 2;
    private int audioReadBytes;

    /* --- media objects --------------------------------------------------------------- */

    private MediaCodec videoCodec;
    private MediaCodec audioCodec;
    private MediaMuxer muxer;
    private AudioRecord audioRecord;

    private volatile int videoTrackIndex = -1;
    private volatile int audioTrackIndex = -1;
    private volatile boolean muxerStarted;
    private volatile boolean audioEnabled;

    private Thread videoThread;
    private Thread audioThread;

    /* --- state ----------------------------------------------------------------------- */

    private volatile boolean running;
    private volatile boolean eosRequested;
    private volatile boolean abortRequested;
    private volatile boolean audioStopRequested;

    private volatile long encodedFrames;
    private volatile long droppedFrames;
    private volatile long submittedFrames;
    private volatile long audioSamplesMuxed;
    /** Audio may lead the video timeline by at most this much before it is dropped. */
    private static final long AUDIO_AHEAD_LIMIT_US = 150_000L;
    private volatile long audioAheadDrops;
    private volatile long statCopyUs;
    private volatile long statInputWaitUs;
    private volatile long statFrames;
    private volatile boolean pendingAudio;
    private int pendingAudioSampleRate;
    private int pendingAudioChannels;
    private volatile boolean audioStartRequested;
    /** Direct buffer Unity writes NV12 frames into (zero JNI array marshalling). */
    private java.nio.ByteBuffer directInput;
    private EglRenderer eglRenderer;
    private Surface inputSurface;
    private boolean surfaceMode;
    private boolean forceByteBuffer;
    private String lastOutputPath;
    private boolean lastWithAudio;
    private int lastAudioSampleRate = 48000;
    private int lastAudioChannels = 1;
    private boolean retriedWithoutSurface;
    /** Samples that could not be written because the muxer had not started yet. */
    private volatile long muxerNotReadyDrops;
    private volatile String lastError;
    private volatile String fatalError;

    /** Monotonic microsecond origin shared by video (caller supplied) and audio. */
    private volatile long originUs;
    /**
     * One-time alignment term applied to the audio clock only, so audio lands on the same
     * timeline as the caller's video PTS. Video timestamps are never modified.
     */
    private volatile long audioOffsetUs;
    private volatile boolean audioOffsetLatched;

    /** PTS clamping state, touched only by the owning thread. */
    private long lastVideoPtsUs = -1L;
    private long lastAudioPtsUs = -1L;

    private MediaCodec.BufferInfo videoInfo;
    private MediaCodec.BufferInfo audioInfo;

    private final AudioTimestamp audioTimestamp = new AudioTimestamp();

    /** One queued frame: data already copied into a pooled buffer. */
    private static final class Frame {
        final byte[] data;
        final long ptsUs;
        final boolean keyFrame;

        Frame(byte[] data, long ptsUs, boolean keyFrame) {
            this.data = data;
            this.ptsUs = ptsUs;
            this.keyFrame = keyFrame;
        }
    }

    /** Result of encoder enumeration. */
    private static final class EncoderChoice {
        final String name;
        final int colorFormat;
        final boolean flexible;
        final MediaCodecInfo.CodecCapabilities caps;

        EncoderChoice(String name, int colorFormat, boolean flexible,
                      MediaCodecInfo.CodecCapabilities caps) {
            this.name = name;
            this.colorFormat = colorFormat;
            this.flexible = flexible;
            this.caps = caps;
        }
    }

    public Mp4Recorder() {
        // Nothing to do; all resources are created in start().
    }

    /* ================================================================================= */
    /* Public API                                                                        */
    /* ================================================================================= */

    /**
     * Starts a recording session.
     *
     * @param outputPath       absolute path of the .mp4 to create (overwritten)
     * @param width            frame width in pixels, must be even
     * @param height           frame height in pixels, must be even
     * @param fps              target frame rate (pacing is the caller's job)
     * @param bitRate          video bit rate in bits/s
     * @param codec            "hevc" for H.265, anything else for H.264
     * @param withAudio        true to add an AAC audio track
     * @param audioSampleRate  audio sample rate, e.g. 48000
     * @param audioChannels    1 (mono) or 2 (stereo)
     * @return null on success, otherwise a human readable error string
     */
    public String start(String outputPath, int width, int height, int fps, int bitRate,
                        String codec, boolean withAudio, int audioSampleRate, int audioChannels) {
        synchronized (lifecycleLock) {
            if (running) {
                return "already running";
            }
            try {
                if (outputPath == null || outputPath.trim().length() == 0) {
                    return failStart("outputPath is null or empty");
                }
                if (width <= 0 || height <= 0) {
                    return failStart("invalid dimensions " + width + "x" + height);
                }
                if ((width & 1) != 0 || (height & 1) != 0) {
                    return failStart("dimensions must be even: " + width + "x" + height);
                }
                long fs = ((long) width * (long) height * 3L) / 2L;
                if (fs > Integer.MAX_VALUE - 8) {
                    return failStart("frame too large");
                }

                prepareState(width, height, fps, bitRate, fs);
                lastOutputPath = outputPath;
                lastWithAudio = withAudio;
                lastAudioSampleRate = audioSampleRate;
                lastAudioChannels = audioChannels;

                try {
                    directInput = java.nio.ByteBuffer.allocateDirect((int) fs);
                } catch (Throwable t) {
                    directInput = null;
                    Log.w(TAG, "direct buffer allocation failed: " + describe(t));
                }

                requestedCodec = (codec != null && codec.trim().equalsIgnoreCase("hevc"))
                        ? "hevc" : "h264";
                mime = "hevc".equals(requestedCodec) ? MIME_HEVC : MIME_AVC;

                EncoderChoice choice;
                try {
                    choice = chooseEncoder(mime, width, height, fps);
                } catch (Throwable t) {
                    return failStart("encoder enumeration failed: " + describe(t));
                }
                if (choice == null) {
                    return failStart("no " + mime + " encoder supports byte-buffer "
                            + width + "x" + height + " input (semi-planar or flexible YUV)");
                }
                encoderName = choice.name;
                colorFormat = choice.colorFormat;
                flexibleInput = choice.flexible;

                // Muxer first: a bad path should fail before any codec is spun up.
                try {
                    muxer = new MediaMuxer(outputPath, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
                } catch (Throwable t) {
                    return failStart("cannot create muxer for " + outputPath + ": " + describe(t));
                }

                try {
                    configureVideoCodec(choice);
                } catch (Throwable t) {
                    return failStart("video codec '" + choice.name + "' configure/start failed: "
                            + describe(t));
                }

                if (choice.colorFormat == MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) {
                    surfaceMode = true;
                    try {
                        eglRenderer = new EglRenderer();
                        if (!eglRenderer.init(inputSurface, width, height, true)) {
                            return retryWithoutSurface("EGL renderer initialisation failed");
                        }
                    } catch (Throwable t) {
                        return failStart("surface input setup failed: " + describe(t));
                    }
                }

                // Audio is best effort: a failure downgrades to video-only rather than
                // aborting a session that is otherwise perfectly usable.
                // Audio is started lazily on the first video frame (see ensureAudioStarted) so the
                // two tracks share the same zero point instead of audio leading by the startup gap.
                pendingAudio = withAudio;
                pendingAudioSampleRate = audioSampleRate;
                pendingAudioChannels = audioChannels;

                videoThread = new Thread(new Runnable() {
                    @Override
                    public void run() {
                        videoLoop();
                    }
                }, "QuestCam-VideoEnc");
                videoThread.setDaemon(true);
                videoThread.start();

                running = true;
                Log.i(TAG, "start: " + width + "x" + height + "@" + fps + " " + requestedCodec
                        + " encoder=" + encoderName
                        + " colorFormat=" + colorFormatOf(colorFormat)
                        + (surfaceMode ? " (surface/EGL path)" : (flexibleInput ? " (flexible image path)" : " (semi-planar buffer path)"))
                        + " bitRate=" + bitRate
                        + " audio=" + (audioEnabled ? (audioSampleRate + "Hz/" + audioChannels + "ch") : "off")
                        + " out=" + outputPath);
                return null;
            } catch (Throwable t) {
                Log.e(TAG, "start failed", t);
                return failStart("start failed: " + describe(t));
            }
        }
    }

    /**
     * Queues one NV12 frame. The bytes are copied immediately into an internal pooled
     * buffer, so the caller may reuse {@code nv12} as soon as this method returns.
     *
     * <p>Never blocks on the encoder. If the queue is full the oldest queued frame is
     * discarded and counted in {@link #getDroppedFrames()}.
     *
     * @param nv12            width*height*3/2 bytes of NV12, or null to skip
     * @param ptsUs           presentation timestamp in microseconds (caller clock)
     * @param requestKeyFrame ask the encoder for a key frame on this frame
     */
    public void pushVideo(byte[] nv12, long ptsUs, boolean requestKeyFrame) {
        try {
            if (!running || abortRequested) {
                return;
            }
            ensureAudioStarted();
            if (nv12 == null) {
                droppedFrames++;
                return;
            }
            if (nv12.length < frameSize) {
                droppedFrames++;
                lastError = "pushVideo: buffer too small (" + nv12.length + " < " + frameSize + ")";
                Log.e(TAG, lastError);
                return;
            }

            byte[] stage = bufferPool.poll();
            if (stage == null) {
                // All staging buffers busy: recycle the oldest queued frame.
                Frame oldest = queue.poll();
                if (oldest != null) {
                    droppedFrames++;
                    bufferPool.offer(oldest.data);
                    stage = bufferPool.poll();
                }
            }
            if (stage == null) {
                droppedFrames++;
                return;
            }

            long _t0 = System.nanoTime();
            System.arraycopy(nv12, 0, stage, 0, frameSize);
            statCopyUs += (System.nanoTime() - _t0) / 1000L;

            if (!queue.offer(new Frame(stage, ptsUs, requestKeyFrame))) {
                // Lost the race against the encoder thread; recycle and count as dropped.
                bufferPool.offer(stage);
                droppedFrames++;
                return;
            }
            submittedFrames++;
            if (!audioOffsetLatched) {
                audioOffsetLatched = true;
                latchAudioOffset(ptsUs);
            }
        } catch (Throwable t) {
            lastError = "pushVideo failed: " + describe(t);
            Log.e(TAG, lastError, t);
        }
    }

    /**
     * Stops recording, drains both encoders, writes the MP4 index (moov) and releases all
     * resources. Blocks until the muxer is closed. Idempotent.
     *
     * @return null on success, otherwise an error string
     */
    public String finish() {
        synchronized (lifecycleLock) {
            if (!running) {
                return null;
            }
            running = false;
            Log.i(TAG, "finish: draining");
            try {
                eosRequested = true;
        // Cut audio at the moment we stop: otherwise the microphone keeps capturing while the
        // video drains and the file ends up with an audio tail longer than the picture.
        audioEnabled = false;
                stopAudioThread(true);
                joinQuietly(videoThread, 8000L);
                if (videoThread != null && videoThread.isAlive()) {
                    Log.w(TAG, "finish: video thread stuck, forcing codec stop");
                    try {
                        if (videoCodec != null) {

        if (eglRenderer != null) {
            eglRenderer.release();
            eglRenderer = null;
        }
        if (inputSurface != null) {
            try { inputSurface.release(); } catch (Throwable t) { }
            inputSurface = null;
        }
        surfaceMode = false;
                            videoCodec.stop();
                        }
                    } catch (Throwable t) {
                        Log.w(TAG, "forced video codec stop failed: " + describe(t));
                    }
                    joinQuietly(videoThread, 1500L);
                }
                videoThread = null;
            } catch (Throwable t) {
                Log.e(TAG, "finish: drain failed", t);
                if (fatalError == null) {
                    fatalError = "finish failed: " + describe(t);
                }
            } finally {
                stopMuxer();
                releaseVideoCodec();
                releaseAudio();
            }
            Log.i(TAG, "timings: frames=" + statFrames
                + " avgCopyMs=" + (statFrames > 0 ? (statCopyUs / 1000.0 / statFrames) : 0)
                + " avgInputWaitMs=" + (statFrames > 0 ? (statInputWaitUs / 1000.0 / statFrames) : 0));
        Log.i(TAG, "finish: submitted=" + submittedFrames + " muxed=" + encodedFrames
                    + " dropped=" + droppedFrames + " audioSamples=" + audioSamplesMuxed
                + " audioAheadDrops=" + audioAheadDrops
                    + " notReadyDrops=" + muxerNotReadyDrops);
            return finishResult();
        }
    }

    /**
     * Aborts recording as quickly as possible. The MP4 is still finalised (best effort) so
     * the file is not left without a moov atom; the file is not deleted.
     */
    public void cancel() {
        synchronized (lifecycleLock) {
            if (!running) {
                return;
            }
            running = false;
            abortRequested = true;
            Log.i(TAG, "cancel: aborting");
            try {
                stopAudioThread(false);
                joinQuietly(videoThread, 1200L);
                if (videoThread != null && videoThread.isAlive()) {
                    try {
                        if (videoCodec != null) {
                            videoCodec.stop();
                        }
                    } catch (Throwable t) {
                        Log.w(TAG, "cancel: forced video codec stop failed: " + describe(t));
                    }
                    joinQuietly(videoThread, 800L);
                }
                videoThread = null;
            } catch (Throwable t) {
                Log.e(TAG, "cancel failed", t);
            } finally {
                stopMuxer();
                releaseVideoCodec();
                releaseAudio();
            }
        }
    }

    private void ensureAudioStarted() {
        if (!pendingAudio || audioStartRequested) {
            return;
        }
        audioStartRequested = true;
        try {
            // Audio starts together with the first video frame, so anchor its clock here and
            // skip the latch: the first audio sample and the first video frame share PTS 0.
            originUs = System.nanoTime() / 1000L;
            audioOffsetUs = 0L;
            audioOffsetLatched = true;
            startAudio(pendingAudioSampleRate, pendingAudioChannels);
        } catch (Throwable t) {
            Log.w(TAG, "audio start failed: " + describe(t));
        }
    }

    /** Direct ByteBuffer of frameSize bytes that the caller can fill before pushVideoDirect. */
    public java.nio.ByteBuffer getDirectBuffer() {
        return directInput;
    }

    /** Same as pushVideo but takes the frame from the direct input buffer. */
    public void pushVideoDirect(long ptsUs, boolean requestKeyFrame) {
        try {
            if (!running || abortRequested || directInput == null) {
                return;
            }
            ensureAudioStarted();
            byte[] stage = bufferPool.poll();
            if (stage == null) {
                Frame oldest = queue.poll();
                if (oldest != null) {
                    droppedFrames++;
                    bufferPool.offer(oldest.data);
                    stage = bufferPool.poll();
                }
            }
            if (stage == null) {
                droppedFrames++;
                return;
            }

            long _t0 = System.nanoTime();
            directInput.position(0);
            directInput.limit(frameSize);
            directInput.get(stage, 0, frameSize);
            statCopyUs += (System.nanoTime() - _t0) / 1000L;

            if (!queue.offer(new Frame(stage, ptsUs, requestKeyFrame))) {
                bufferPool.offer(stage);
                droppedFrames++;
                return;
            }
            submittedFrames++;
            if (!audioOffsetLatched) {
                audioOffsetLatched = true;
                latchAudioOffset(ptsUs);
            }
        } catch (Throwable t) {
            lastError = "pushVideoDirect failed: " + describe(t);
            Log.e(TAG, lastError, t);
        }
    }

    public boolean isRunning() {
        return running;
    }

    /** Number of encoded video samples written to the muxer. */
    public long getEncodedFrames() {
        return encodedFrames;
    }

    /** Number of frames discarded because the hand-off queue was full. */
    public long getDroppedFrames() {
        return droppedFrames;
    }

    public String getLastError() {
        return lastError;
    }

    /** Name of the MediaCodec encoder chosen for this session, or null. */
    public String getEncoderName() {
        return encoderName;
    }

    /** Colour format passed to the encoder (0 when no session has started). */
    public int getConfiguredColorFormat() {
        return colorFormat;
    }

    /* ================================================================================= */
    /* Setup                                                                             */
    /* ================================================================================= */

    private void prepareState(int w, int h, int f, int br, long fs) {
        width = w;
        height = h;
        fps = f > 0 ? f : 30;
        bitRate = br > 0 ? br : Math.max(1, w * h * 4);
        frameSize = (int) fs;

        queue.clear();
        bufferPool.clear();
        for (int i = 0; i < POOL_SIZE; i++) {
            bufferPool.offer(new byte[frameSize]);
        }

        videoTrackIndex = -1;
        audioTrackIndex = -1;
        muxerStarted = false;
        audioEnabled = false;
        eosRequested = false;
        abortRequested = false;
        audioStopRequested = false;
        encodedFrames = 0L;
        droppedFrames = 0L;
        submittedFrames = 0L;
        muxerNotReadyDrops = 0L;
        audioSamplesMuxed = 0L;
        audioAheadDrops = 0L;
        lastError = null;
        fatalError = null;
        lastVideoPtsUs = -1L;
        lastAudioPtsUs = -1L;
        encoderName = null;
        colorFormat = 0;
        flexibleInput = false;
        videoInfo = new MediaCodec.BufferInfo();
        audioInfo = new MediaCodec.BufferInfo();
        audioOffsetUs = 0L;
        audioOffsetLatched = false;
        originUs = System.nanoTime() / 1000L;
    }

    /**
     * Picks the best encoder advertising the requested MIME, the requested geometry and a
     * byte-buffer friendly YUV colour format. Hardware and "c2.qti" are preferred.
     */
    private EncoderChoice chooseEncoder(String wantMime, int w, int h, int rate) {
        MediaCodecList list = new MediaCodecList(MediaCodecList.ALL_CODECS);
        MediaCodecInfo[] infos = list.getCodecInfos();
        EncoderChoice best = null;
        int bestScore = Integer.MIN_VALUE;
        int candidates = 0;

        for (MediaCodecInfo ci : infos) {
            if (ci == null || !ci.isEncoder()) {
                continue;
            }
            String[] types;
            try {
                types = ci.getSupportedTypes();
            } catch (Throwable t) {
                continue;
            }
            if (types == null) {
                continue;
            }
            boolean typeOk = false;
            for (String type : types) {
                if (type != null && type.equalsIgnoreCase(wantMime)) {
                    typeOk = true;
                    break;
                }
            }
            if (!typeOk) {
                continue;
            }

            MediaCodecInfo.CodecCapabilities caps;
            try {
                caps = ci.getCapabilitiesForType(wantMime);
            } catch (Throwable t) {
                continue;
            }
            if (caps == null) {
                continue;
            }

            MediaCodecInfo.VideoCapabilities vc = null;
            try {
                vc = caps.getVideoCapabilities();
            } catch (Throwable t) {
                vc = null;
            }
            if (vc != null) {
                boolean sizeOk;
                try {
                    sizeOk = vc.isSizeSupported(w, h);
                } catch (Throwable t) {
                    sizeOk = false;
                }
                if (!sizeOk) {
                    continue;
                }
                try {
                    if (!vc.areSizeAndRateSupported(w, h, rate)) {
                        Log.w(TAG, "encoder " + ci.getName() + " does not advertise " + w + "x" + h
                                + "@" + rate + "; trying anyway");
                    }
                } catch (Throwable t) {
                    // ignore, size support already established
                }
            }

            // colorFormats is a public field on CodecCapabilities (no getter exists).
            int[] formats = caps.colorFormats;
            boolean semiPlanar = false;
            boolean flexible = false;
            boolean surfaceInput = false;
            if (formats != null) {
                for (int fmt : formats) {
                    if (fmt == MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420SemiPlanar) {
                        semiPlanar = true;
                    }
                    if (fmt == MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible) {
                        flexible = true;
                    }
                    if (fmt == MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) {
                        surfaceInput = true;
                    }
                }
            }
            if (!semiPlanar && !flexible && !surfaceInput) {
                continue;
            }

            candidates++;
            boolean hardware = false;
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                try {
                    hardware = ci.isHardwareAccelerated();
                } catch (Throwable t) {
                    hardware = false;
                }
            }
            String name = ci.getName() == null ? "" : ci.getName();

            int score = 0;
            if (hardware) {
                score += 1000;
            }
            if (name.contains("c2.qti")) {
                score += 500;
            }
            if (surfaceInput && !forceByteBuffer) {
                // Surface input copies nothing through the CPU inside the codec and is an
                // order of magnitude faster than byte buffers on this platform.
                score += 900;
            }
            if (semiPlanar) {
                score += 200;
            }
            if (name.startsWith("OMX.")) {
                score -= 50;
            }

            Log.v(TAG, "encoder candidate " + name + " hw=" + hardware + " semiPlanar="
                    + semiPlanar + " flexible=" + flexible + " surface=" + surfaceInput
                    + " score=" + score);

            if (score > bestScore) {
                bestScore = score;
                int chosen = surfaceInput
                        ? MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface
                        : (semiPlanar
                        ? MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420SemiPlanar
                        : MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible);
                best = new EncoderChoice(name, chosen, !semiPlanar && !surfaceInput, caps);
            }
        }

        Log.i(TAG, "chooseEncoder(" + wantMime + "): " + candidates + " candidate(s), best="
                + (best == null ? "none" : best.name));
        return best;
    }

    private void configureVideoCodec(EncoderChoice choice) throws Exception {
        MediaFormat format = MediaFormat.createVideoFormat(mime, width, height);
        if (choice.colorFormat != MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) {
            format.setInteger(MediaFormat.KEY_COLOR_FORMAT, choice.colorFormat);
        }
        format.setInteger(MediaFormat.KEY_BIT_RATE, bitRate);
        format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
        format.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1);
        format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, frameSize);

        int bitrateMode = chooseBitrateMode(choice.caps);
        try {
            format.setInteger(MediaFormat.KEY_BITRATE_MODE, bitrateMode);
        } catch (Throwable t) {
            Log.w(TAG, "KEY_BITRATE_MODE not accepted: " + describe(t));
        }

        videoCodec = MediaCodec.createByCodecName(choice.name);
        videoCodec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
        if (choice.colorFormat == MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface) {
            // Must happen between configure() and start().
            inputSurface = videoCodec.createInputSurface();
        }
        videoCodec.start();
    }

    private int chooseBitrateMode(MediaCodecInfo.CodecCapabilities caps) {
        int vbr = MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR;
        int cbr = MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR;
        try {
            MediaCodecInfo.EncoderCapabilities ec = caps.getEncoderCapabilities();
            if (ec != null) {
                if (ec.isBitrateModeSupported(vbr)) {
                    return vbr;
                }
                if (ec.isBitrateModeSupported(cbr)) {
                    return cbr;
                }
            }
        } catch (Throwable t) {
            Log.w(TAG, "bitrate mode query failed: " + describe(t));
        }
        return vbr;
    }

    /* ================================================================================= */
    /* Video pipeline                                                                    */
    /* ================================================================================= */

    private void videoLoop() {
        Frame pending = null;
        boolean inputDone = false;
        boolean outputDone = false;
        try {
            while (!abortRequested) {
                if (!inputDone) {
                    if (pending == null) {
                        pending = queue.poll();
                    }
                    if (pending != null) {
                        long pts = pending.ptsUs;
                        if (pts <= lastVideoPtsUs) {
                            pts = lastVideoPtsUs + 1L;
                        }
                        if (surfaceMode) {
                            if (pending.keyFrame) {
                                requestSyncFrame();
                            }
                            if (eglRenderer != null && eglRenderer.render(pending.data, pts)) {
                                lastVideoPtsUs = pts;
                                statFrames++;
                            } else {
                                droppedFrames++;
                            }
                            bufferPool.offer(pending.data);
                            pending = null;
                        } else {
                            int index = videoCodec.dequeueInputBuffer(VIDEO_TIMEOUT_US);
                            if (index >= 0) {
                                statFrames++;
                                if (pending.keyFrame) {
                                    requestSyncFrame();
                                }
                                fillVideoInput(index, pending);
                                int flags = pending.keyFrame ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0;
                                videoCodec.queueInputBuffer(index, 0, frameSize, pts, flags);
                                lastVideoPtsUs = pts;
                                bufferPool.offer(pending.data);
                                pending = null;
                            }
                        }
                    } else if (eosRequested) {
                        if (surfaceMode) {
                            try {
                                videoCodec.signalEndOfInputStream();
                                Log.i(TAG, "video: EOS signalled (surface mode)");
                            } catch (Throwable t) {
                                Log.w(TAG, "signalEndOfInputStream failed: " + describe(t));
                            }
                            inputDone = true;
                        } else {
                            int index = videoCodec.dequeueInputBuffer(VIDEO_TIMEOUT_US);
                            if (index >= 0) {
                                long pts = Math.max(0L, lastVideoPtsUs + 1L);
                                videoCodec.queueInputBuffer(index, 0, 0, pts,
                                        MediaCodec.BUFFER_FLAG_END_OF_STREAM);
                                inputDone = true;
                                Log.i(TAG, "video: EOS queued at pts=" + pts);
                            }
                        }
                    }
                }

                outputDone = drainVideo(inputDone);
                if (inputDone && outputDone) {
                    break;
                }
            }
        } catch (Throwable t) {
            lastError = "video encoder thread: " + describe(t);
            if (fatalError == null) {
                fatalError = lastError;
            }
            Log.e(TAG, "video encoder thread died", t);
        } finally {
            if (pending != null) {
                bufferPool.offer(pending.data);
            }
            Log.i(TAG, "video thread exit: inputDone=" + inputDone + " outputDone=" + outputDone);
        }
    }

    private void fillVideoInput(int index, Frame frame) throws Exception {
        // Prefer the Image plane view: it exposes the encoder's real rowStride / sliceHeight,
        // so padding rows below the visible image are written with neutral values instead of
        // being left as garbage (which shows up as green/black stripes at the bottom of the clip).
        Image image = null;
        try {
            image = videoCodec.getInputImage(index);
        } catch (Throwable t) {
            Log.w(TAG, "getInputImage failed, falling back to byte buffer: " + describe(t));
        }
        if (image != null) {
            Image.Plane[] planes = image.getPlanes();
            if (planes != null && planes.length >= 2) {
                fillFromNv12(planes, frame.data);
                return;
            }
        }
        fallbackFillByteBuffer(index, frame.data);
    }

    private void fallbackFillByteBuffer(int index, byte[] nv12) throws Exception {
        ByteBuffer buffer = videoCodec.getInputBuffer(index);
        if (buffer == null) {
            throw new IllegalStateException("getInputBuffer(" + index + ") returned null");
        }
        buffer.clear();
        if (buffer.remaining() < frameSize) {
            throw new IllegalStateException("input buffer too small: " + buffer.remaining()
                    + " < " + frameSize);
        }
        buffer.put(nv12, 0, frameSize);
        // Anything the encoder asked for beyond our image gets limited-range black.
        int rest = buffer.remaining();
        for (int i = 0; i < rest; i++) {
            buffer.put((byte) 0x10);
        }
        buffer.position(0);
        buffer.limit(frameSize);
    }

    /**
     * Expands the caller's NV12 buffer into the encoder's Image planes, honouring each plane's
     * rowStride/pixelStride. Every plane is pre-filled with neutral limited-range values, so
     * padding rows/columns (slice height larger than the image) stay black instead of garbage.
     * Handles the 3-plane view of a semi-planar buffer (U and V share memory, pixelStride 2)
     * and a genuinely separate 2-plane interleaved layout.
     */
    private void fillFromNv12(Image.Plane[] planes, byte[] nv12) {
        final int w = width;
        final int h = height;
        final int uvBase = w * h;
        final int halfW = w / 2;
        final int halfH = h / 2;

        // ---- Y ----
        Image.Plane yPlane = planes[0];
        ByteBuffer yBuf = yPlane.getBuffer();
        int yRowStride = Math.max(1, yPlane.getRowStride());
        int yPixelStride = Math.max(1, yPlane.getPixelStride());
        fillNeutral(yBuf, (byte) 0x10);

        int yRows = yRowStride > 0 ? yBuf.capacity() / yRowStride : h;
        int yCopyRows = Math.min(h, yRows > 0 ? yRows : h);
        for (int y = 0; y < yCopyRows; y++) {
            int dst = y * yRowStride;
            int src = y * w;
            if (yPixelStride == 1) {
                if (dst + w <= yBuf.capacity()) {
                    for (int x = 0; x < w; x++) {
                        yBuf.put(dst + x, nv12[src + x]);
                    }
                } else {
                    for (int x = 0; x < w && dst + x < yBuf.capacity(); x++) {
                        yBuf.put(dst + x, nv12[src + x]);
                    }
                }
            } else {
                for (int x = 0; x < w; x++) {
                    int pos = dst + x * yPixelStride;
                    if (pos >= yBuf.capacity()) break;
                    yBuf.put(pos, nv12[src + x]);
                }
            }
        }

        // ---- chroma ----
        if (planes.length >= 3) {
            Image.Plane uPlane = planes[1];
            Image.Plane vPlane = planes[2];
            ByteBuffer uBuf = uPlane.getBuffer();
            ByteBuffer vBuf = vPlane.getBuffer();
            int uRowStride = Math.max(1, uPlane.getRowStride());
            int uPixelStride = Math.max(1, uPlane.getPixelStride());
            int vRowStride = Math.max(1, vPlane.getRowStride());
            int vPixelStride = Math.max(1, vPlane.getPixelStride());
            fillNeutral(uBuf, (byte) 0x80);
            fillNeutral(vBuf, (byte) 0x80);

            int uRows = uBuf.capacity() / uRowStride;
            int uCopyRows = Math.min(halfH, uRows > 0 ? uRows : halfH);
            for (int y = 0; y < uCopyRows; y++) {
                int uRow = y * uRowStride;
                int vRow = y * vRowStride;
                int src = uvBase + y * w;
                for (int x = 0; x < halfW; x++) {
                    int uPos = uRow + x * uPixelStride;
                    int vPos = vRow + x * vPixelStride;
                    if (uPos < uBuf.capacity()) uBuf.put(uPos, nv12[src + x * 2]);
                    if (vPos < vBuf.capacity()) vBuf.put(vPos, nv12[src + x * 2 + 1]);
                }
            }
        } else {
            // 2-plane layout: planes[1] holds interleaved CbCr.
            Image.Plane uvPlane = planes[1];
            ByteBuffer uvBuf = uvPlane.getBuffer();
            int uvRowStride = Math.max(1, uvPlane.getRowStride());
            int uvPixelStride = Math.max(1, uvPlane.getPixelStride());
            fillNeutral(uvBuf, (byte) 0x80);

            int uvRows = uvBuf.capacity() / uvRowStride;
            int uvCopyRows = Math.min(halfH, uvRows > 0 ? uvRows : halfH);
            for (int y = 0; y < uvCopyRows; y++) {
                int dstRow = y * uvRowStride;
                int src = uvBase + y * w;
                for (int x = 0; x < halfW; x++) {
                    int cbPos = dstRow + x * uvPixelStride;
                    int crPos = cbPos + 1;
                    if (cbPos < uvBuf.capacity()) uvBuf.put(cbPos, nv12[src + x * 2]);
                    if (crPos < uvBuf.capacity()) uvBuf.put(crPos, nv12[src + x * 2 + 1]);
                }
            }
        }
    }

    /** Writes <paramref name="value"/> into every byte of the plane without moving its position. */
    private static void fillNeutral(ByteBuffer buffer, byte value) {
        int capacity = buffer.capacity();
        for (int i = 0; i < capacity; i++) {
            buffer.put(i, value);
        }
    }

    /** @return true when the end-of-stream output buffer has been seen. */
    private boolean drainVideo(boolean inputDone) {
        int idle = 0;
        while (!abortRequested) {
            int index;
            try {
                index = videoCodec.dequeueOutputBuffer(videoInfo, VIDEO_TIMEOUT_US);
            } catch (Throwable t) {
                lastError = "dequeueOutputBuffer(video) failed: " + describe(t);
                if (fatalError == null) {
                    fatalError = lastError;
                }
                Log.e(TAG, lastError, t);
                return true;
            }

            if (index == MediaCodec.INFO_TRY_AGAIN_LATER) {
                if (!inputDone) {
                    return false;
                }
                if (++idle > 2000) {
                    lastError = "timed out waiting for video EOS";
                    Log.e(TAG, lastError);
                    return true;
                }
                continue;
            }
            if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                onVideoFormatChanged();
                continue;
            }
            if (index == MediaCodec.INFO_OUTPUT_BUFFERS_CHANGED) {
                // Legacy signal; getOutputBuffer(index) is always used, nothing to cache.
                continue;
            }
            if (index < 0) {
                continue;
            }

            boolean isConfig = (videoInfo.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0;
            if (!isConfig && videoInfo.size > 0) {
                writeVideoSample(index);
            }
            try {
                videoCodec.releaseOutputBuffer(index, false);
            } catch (Throwable t) {
                Log.w(TAG, "releaseOutputBuffer(video) failed: " + describe(t));
            }
            if ((videoInfo.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) {
                Log.i(TAG, "video: EOS received");
                return true;
            }
            if (!inputDone) {
                // Keep draining while there is work, but do not block the feed loop when
                // the encoder has nothing pending.
                idle++;
                if (idle > 64) {
                    return false;
                }
            }
        }
        return false;
    }

    private void writeVideoSample(int index) {
        ByteBuffer out = null;
        try {
            out = videoCodec.getOutputBuffer(index);
        } catch (Throwable t) {
            Log.w(TAG, "getOutputBuffer(video) failed: " + describe(t));
        }
        if (out == null) {
            return;
        }
        synchronized (muxerLock) {
            if (!muxerStarted || videoTrackIndex < 0 || muxer == null) {
                // Dropped: the muxer cannot accept samples until every track is added.
                muxerNotReadyDrops++;
                if (muxerNotReadyDrops == 1L) {
                    Log.w(TAG, "video sample arrived before the muxer started; dropping early samples");
                }
                return;
            }
            try {
                out.position(videoInfo.offset);
                out.limit(videoInfo.offset + videoInfo.size);
                muxer.writeSampleData(videoTrackIndex, out, videoInfo);
                encodedFrames++;
            } catch (Throwable t) {
                lastError = "writeSampleData(video) failed: " + describe(t);
                Log.e(TAG, lastError, t);
            }
        }
    }

    private void onVideoFormatChanged() {
        MediaFormat format;
        try {
            format = videoCodec.getOutputFormat();
        } catch (Throwable t) {
            fatalError = "getOutputFormat(video) failed: " + describe(t);
            Log.e(TAG, fatalError, t);
            return;
        }
        synchronized (muxerLock) {
            if (muxer == null) {
                return;
            }
            if (videoTrackIndex < 0 && !muxerStarted) {
                try {
                    videoTrackIndex = muxer.addTrack(format);
                    Log.i(TAG, "video track #" + videoTrackIndex + " " + format);
                } catch (Throwable t) {
                    fatalError = "muxer.addTrack(video) failed: " + describe(t);
                    Log.e(TAG, fatalError, t);
                    return;
                }
            }
            maybeStartMuxerLocked();
        }
    }

    /** Requests a key frame from the encoder (best effort, errors are ignored). */
    private void requestSyncFrame() {
        try {
            Bundle params = new Bundle();
            params.putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0);
            videoCodec.setParameters(params);
        } catch (Throwable t) {
            Log.w(TAG, "requestSyncFrame failed (ignored): " + describe(t));
        }
    }

    /* ================================================================================= */
    /* Audio pipeline                                                                    */
    /* ================================================================================= */

    private void startAudio(int sampleRate, int channels) {
        AudioRecord record = null;
        MediaCodec codec = null;
        try {
            audioSampleRate = sampleRate > 0 ? sampleRate : 48000;
            audioChannels = channels == 1 ? 1 : 2;
            int channelMask = audioChannels == 1
                    ? AudioFormat.CHANNEL_IN_MONO : AudioFormat.CHANNEL_IN_STEREO;

            int minBuf = AudioRecord.getMinBufferSize(audioSampleRate, channelMask,
                    AudioFormat.ENCODING_PCM_16BIT);
            if (minBuf <= 0) {
                softError("audio disabled: getMinBufferSize=" + minBuf);
                return;
            }
            int recordBufBytes = Math.max(minBuf * 4, 4096);
            audioReadBytes = Math.max(minBuf, 2048);
            audioReadBytes -= audioReadBytes % (2 * audioChannels);
            if (audioReadBytes <= 0) {
                audioReadBytes = 2048;
            }

            record = createAudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION,
                    audioSampleRate, channelMask, recordBufBytes);
            if (record == null) {
                record = createAudioRecord(MediaRecorder.AudioSource.MIC,
                        audioSampleRate, channelMask, recordBufBytes);
            }
            if (record == null) {
                softError("audio disabled: could not create AudioRecord");
                return;
            }

            MediaFormat format = MediaFormat.createAudioFormat(MIME_AAC, audioSampleRate,
                    audioChannels);
            format.setInteger(MediaFormat.KEY_AAC_PROFILE,
                    MediaCodecInfo.CodecProfileLevel.AACObjectLC);
            format.setInteger(MediaFormat.KEY_BIT_RATE,
                    audioChannels == 1 ? 96000 : 128000);
            format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, 16384);

            codec = MediaCodec.createEncoderByType(MIME_AAC);
            codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
            codec.start();

            try {
                record.startRecording();
            } catch (Throwable t) {
                softError("audio disabled: startRecording failed: " + describe(t));
                safeRelease(codec);
                safeRelease(record);
                return;
            }
            if (record.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) {
                softError("audio disabled: AudioRecord not recording");
                safeRelease(codec);
                safeRelease(record);
                return;
            }

            audioRecord = record;
            audioCodec = codec;
            audioEnabled = true;
            audioStopRequested = false;
            audioThread = new Thread(new Runnable() {
                @Override
                public void run() {
                    audioLoop();
                }
            }, "QuestCam-AudioEnc");
            audioThread.setDaemon(true);
            audioThread.start();
            Log.i(TAG, "audio started: " + audioSampleRate + "Hz " + audioChannels + "ch");
        } catch (Throwable t) {
            softError("audio disabled: " + describe(t));
            safeRelease(codec);
            safeRelease(record);
        }
    }

    private AudioRecord createAudioRecord(int source, int sampleRate, int channelMask, int bufBytes) {
        try {
            AudioRecord record = new AudioRecord(source, sampleRate, channelMask,
                    AudioFormat.ENCODING_PCM_16BIT, bufBytes);
            if (record.getState() != AudioRecord.STATE_INITIALIZED) {
                record.release();
                return null;
            }
            return record;
        } catch (Throwable t) {
            Log.w(TAG, "AudioRecord(source=" + source + ") failed: " + describe(t));
            return null;
        }
    }

    private void audioLoop() {
        final int frameBytes = 2 * audioChannels;
        final int chunk = Math.max(frameBytes, audioReadBytes - (audioReadBytes % frameBytes));
        final byte[] pcm = new byte[chunk];
        long totalFrames = 0L;
        long loopStartMs = System.currentTimeMillis();
        boolean gaveUpOnTrack = false;

        try {
            while (!audioStopRequested && !abortRequested) {
                int read;
                try {
                    read = audioRecord.read(pcm, 0, chunk);
                } catch (Throwable t) {
                    softError("AudioRecord.read failed: " + describe(t));
                    break;
                }
                if (read < 0) {
                    softError("AudioRecord.read error " + read);
                    break;
                }
                if (read == 0) {
                    continue;
                }
                int frames = read / frameBytes;
                if (frames <= 0) {
                    continue;
                }

                long pts = nextAudioPtsUs(totalFrames, frames);
                feedAudio(pcm, read, pts);
                drainAudio(false);
                totalFrames += frames;

                if (!gaveUpOnTrack && audioTrackIndex < 0
                        && System.currentTimeMillis() - loopStartMs > AUDIO_TRACK_GRACE_MS) {
                    gaveUpOnTrack = true;
                    synchronized (muxerLock) {
                        if (audioTrackIndex < 0 && !muxerStarted) {
                            Log.w(TAG, "audio track not ready after " + AUDIO_TRACK_GRACE_MS
                                    + " ms; continuing video-only");
                            audioEnabled = false;
                            maybeStartMuxerLocked();
                        }
                    }
                }
                if (!audioStopRequested
                        && audioRecord.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) {
                    softError("AudioRecord stopped unexpectedly");
                    break;
                }
            }

            if (!abortRequested && audioCodec != null) {
                try {
                    int index = audioCodec.dequeueInputBuffer(50000);
                    if (index >= 0) {
                        long pts = Math.max(0L, lastAudioPtsUs + 1L);
                        audioCodec.queueInputBuffer(index, 0, 0, pts,
                                MediaCodec.BUFFER_FLAG_END_OF_STREAM);
                    }
                } catch (Throwable t) {
                    Log.w(TAG, "audio EOS queue failed: " + describe(t));
                }
                int guard = 0;
                while (!abortRequested && guard++ < 500) {
                    if (drainAudio(true)) {
                        break;
                    }
                }
            }
        } catch (Throwable t) {
            softError("audio thread: " + describe(t));
        } finally {
            try {
                if (audioRecord != null) {
                    audioRecord.stop();
                }
            } catch (Throwable t) {
                // already stopped / never started
            }
            Log.i(TAG, "audio thread exit: samplesMuxed=" + audioSamplesMuxed);
        }
    }

    /**
     * Aligns the audio clock with the caller's video clock exactly once.
     *
     * <p>The audio origin is {@code System.nanoTime()/1000} taken in {@link #start}. If the
     * caller's PTS clock starts at a different instant (for example when Unity takes its
     * t=0 after {@code start()} returns, or before it), the difference shows up here as a
     * constant offset which is then applied to audio timestamps only. When both clocks
     * already agree the offset is left at zero.
     */
    private void latchAudioOffset(long videoPtsUs) {
        try {
            long elapsedUs = System.nanoTime() / 1000L - originUs;
            long offset = videoPtsUs - elapsedUs;
            if (Math.abs(offset) <= 5000L) {
                return; // already aligned well within a frame
            }
            if (Math.abs(offset) > 2000000L) {
                Log.w(TAG, "ignoring implausible audio/video clock offset " + offset + " us");
                return;
            }
            audioOffsetUs = offset;
            Log.i(TAG, "audio clock aligned to video clock, offset=" + offset + " us");
        } catch (Throwable t) {
            Log.w(TAG, "audio clock alignment failed: " + describe(t));
        }
    }

    /**
     * Audio PTS on the video clock. Origin is System.nanoTime()/1000 captured in start().
     * Uses AudioRecord.getTimestamp(TIMEBASE_MONOTONIC) when it looks sane, otherwise falls
     * back to the accumulated sample count.
     */
    private long nextAudioPtsUs(long totalFrames, int frames) {
        long pts = -1L;
        boolean fromTimestamp = false;

        long sampleClockUs = totalFrames * 1000000L / audioSampleRate + audioOffsetUs;

        if (Build.VERSION.SDK_INT >= 24 && audioRecord != null) {
            try {
                if (audioRecord.getTimestamp(audioTimestamp, AudioTimestamp.TIMEBASE_MONOTONIC)
                        == AudioRecord.SUCCESS && audioTimestamp.nanoTime > 0L) {
                    long candidate = audioTimestamp.nanoTime / 1000L - originUs + audioOffsetUs;
                    if (candidate >= 0L && Math.abs(candidate - sampleClockUs) <= 200000L) {
                        pts = candidate;
                        fromTimestamp = true;
                    }
                }
            } catch (Throwable t) {
                // fall through to the sample clock
            }
        }
        if (pts < 0L) {
            pts = sampleClockUs;
        }
        if (pts < 0L) {
            pts = 0L;
        }
        if (pts <= lastAudioPtsUs) {
            pts = lastAudioPtsUs + 1L;
        }
        lastAudioPtsUs = pts;
        if (!fromTimestamp) {
            Log.v(TAG, "audio pts from sample clock: " + pts);
        }
        return pts;
    }

    private void feedAudio(byte[] pcm, int length, long basePtsUs) {
        final int frameBytes = 2 * audioChannels;
        int offset = 0;
        int guard = 0;
        while (offset < length && !audioStopRequested && !abortRequested && guard++ < 64) {
            int index;
            try {
                index = audioCodec.dequeueInputBuffer(AUDIO_TIMEOUT_US);
            } catch (Throwable t) {
                softError("dequeueInputBuffer(audio) failed: " + describe(t));
                return;
            }
            if (index < 0) {
                return; // encoder busy, drop the remainder of this read
            }
            ByteBuffer buffer;
            try {
                buffer = audioCodec.getInputBuffer(index);
            } catch (Throwable t) {
                buffer = null;
            }
            if (buffer == null) {
                return;
            }
            buffer.clear();
            int room = buffer.remaining();
            int chunk = Math.min(length - offset, room);
            chunk -= chunk % frameBytes;
            if (chunk <= 0) {
                try {
                    audioCodec.queueInputBuffer(index, 0, 0, basePtsUs, 0);
                } catch (Throwable t) {
                    // ignore
                }
                return;
            }
            buffer.put(pcm, offset, chunk);
            long pts = basePtsUs + (offset / frameBytes) * 1000000L / audioSampleRate;
            try {
                audioCodec.queueInputBuffer(index, 0, chunk, pts, 0);
            } catch (Throwable t) {
                softError("queueInputBuffer(audio) failed: " + describe(t));
                return;
            }
            offset += chunk;
        }
    }

    /** @return true when the audio end-of-stream output buffer has been seen. */
    private boolean drainAudio(boolean eosExpected) {
        int idle = 0;
        while (!abortRequested) {
            int index;
            try {
                index = audioCodec.dequeueOutputBuffer(audioInfo,
                        eosExpected ? 10000 : 0);
            } catch (Throwable t) {
                softError("dequeueOutputBuffer(audio) failed: " + describe(t));
                return true;
            }

            if (index == MediaCodec.INFO_TRY_AGAIN_LATER) {
                if (!eosExpected) {
                    return false;
                }
                if (++idle > 300) {
                    softError("timed out waiting for audio EOS");
                    return true;
                }
                continue;
            }
            if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                onAudioFormatChanged();
                continue;
            }
            if (index == MediaCodec.INFO_OUTPUT_BUFFERS_CHANGED) {
                continue;
            }
            if (index < 0) {
                continue;
            }

            boolean isConfig = (audioInfo.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0;
            if (!isConfig && audioInfo.size > 0) {
                writeAudioSample(index);
            }
            try {
                audioCodec.releaseOutputBuffer(index, false);
            } catch (Throwable t) {
                Log.w(TAG, "releaseOutputBuffer(audio) failed: " + describe(t));
            }
            if ((audioInfo.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) {
                return true;
            }
        }
        return false;
    }

    private void writeAudioSample(int index) {
        ByteBuffer out = null;
        try {
            out = audioCodec.getOutputBuffer(index);
        } catch (Throwable t) {
            Log.w(TAG, "getOutputBuffer(audio) failed: " + describe(t));
        }
        if (out == null) {
            return;
        }
        // Keep audio on the video timeline: if the app stalls (paused by the system, GC, etc.)
        // the video pipeline stops producing frames while this thread keeps capturing, which used
        // to leave a long audio tail after a short video. Drop audio that runs far ahead instead.
        long videoPts = lastVideoPtsUs;
        if (eosRequested) {
            return;
        }
        if (videoPts > 0L && audioInfo.presentationTimeUs > videoPts + AUDIO_AHEAD_LIMIT_US) {
            audioAheadDrops++;
            return;
        }
        synchronized (muxerLock) {
            if (!muxerStarted || audioTrackIndex < 0 || muxer == null || !audioEnabled) {
                muxerNotReadyDrops++;
                return;
            }
            try {
                out.position(audioInfo.offset);
                out.limit(audioInfo.offset + audioInfo.size);
                muxer.writeSampleData(audioTrackIndex, out, audioInfo);
                audioSamplesMuxed++;
            } catch (Throwable t) {
                softError("writeSampleData(audio) failed: " + describe(t));
            }
        }
    }

    private void onAudioFormatChanged() {
        MediaFormat format;
        try {
            format = audioCodec.getOutputFormat();
        } catch (Throwable t) {
            softError("getOutputFormat(audio) failed: " + describe(t));
            return;
        }
        synchronized (muxerLock) {
            if (muxer == null) {
                return;
            }
            if (audioTrackIndex < 0 && !muxerStarted) {
                try {
                    audioTrackIndex = muxer.addTrack(format);
                    Log.i(TAG, "audio track #" + audioTrackIndex + " " + format);
                } catch (Throwable t) {
                    softError("muxer.addTrack(audio) failed: " + describe(t));
                    audioEnabled = false;
                    return;
                }
            }
            maybeStartMuxerLocked();
        }
    }

    /* ================================================================================= */
    /* Muxer                                                                             */
    /* ================================================================================= */

    /** Caller must hold {@link #muxerLock}. */
    private void maybeStartMuxerLocked() {
        if (muxer == null || muxerStarted) {
            return;
        }
        if (videoTrackIndex < 0) {
            return;
        }
        if (audioEnabled && audioTrackIndex < 0) {
            return;
        }
        try {
            muxer.start();
            muxerStarted = true;
            Log.i(TAG, "muxer started (video=" + videoTrackIndex + " audio=" + audioTrackIndex + ")");
        } catch (Throwable t) {
            fatalError = "muxer.start failed: " + describe(t);
            Log.e(TAG, fatalError, t);
        }
    }

    private void stopMuxer() {
        synchronized (muxerLock) {
            MediaMuxer local = muxer;
            muxer = null;
            muxerStarted = false;
            if (local == null) {
                return;
            }
            try {
                local.stop();
            } catch (Throwable t) {
                if (fatalError == null) {
                    fatalError = "muxer.stop failed: " + describe(t);
                }
                Log.e(TAG, "muxer.stop failed: " + describe(t), t);
            }
            try {
                local.release();
            } catch (Throwable t) {
                Log.w(TAG, "muxer.release failed: " + describe(t));
            }
        }
    }

    /* ================================================================================= */
    /* Teardown helpers                                                                  */
    /* ================================================================================= */

    private void stopAudioThread(boolean graceful) {
        audioStopRequested = true;
        joinQuietly(audioThread, 400L);
        if (audioThread != null && audioThread.isAlive()) {
            // Unblock a pending AudioRecord.read().
            try {
                if (audioRecord != null) {
                    audioRecord.stop();
                }
            } catch (Throwable t) {
                // not recording
            }
            joinQuietly(audioThread, graceful ? 2000L : 600L);
        }
        if (audioThread != null && audioThread.isAlive()) {
            try {
                if (audioCodec != null) {
                    audioCodec.stop();
                }
            } catch (Throwable t) {
                // already stopped
            }
            joinQuietly(audioThread, 500L);
        }
        audioThread = null;
    }

    private void releaseVideoCodec() {
        MediaCodec codec = videoCodec;
        videoCodec = null;
        if (codec == null) {
            return;
        }
        try {
            codec.stop();
        } catch (Throwable t) {
            // already stopped or never started
        }
        try {
            codec.release();
        } catch (Throwable t) {
            Log.w(TAG, "video codec release failed: " + describe(t));
        }
    }

    private void releaseAudio() {
        MediaCodec codec = audioCodec;
        audioCodec = null;
        AudioRecord record = audioRecord;
        audioRecord = null;
        if (codec != null) {
            try {
                codec.stop();
            } catch (Throwable t) {
                // ignore
            }
            try {
                codec.release();
            } catch (Throwable t) {
                Log.w(TAG, "audio codec release failed: " + describe(t));
            }
        }
        if (record != null) {
            try {
                record.release();
            } catch (Throwable t) {
                Log.w(TAG, "AudioRecord release failed: " + describe(t));
            }
        }
    }

    private void releaseAllQuietly() {
        try {
            stopMuxer();
        } catch (Throwable t) {
            // ignore
        }
        releaseVideoCodec();
        releaseAudio();
    }

    /**
     * Surface input is the fast path, but if EGL cannot be brought up on this device we would
     * otherwise record a black file. Fall back once to the (slower) byte-buffer encoder path so
     * the user still gets an image.
     */
    private String retryWithoutSurface(String reason) {
        if (retriedWithoutSurface) {
            return failStart(reason);
        }
        retriedWithoutSurface = true;
        forceByteBuffer = true;
        Log.w(TAG, "falling back to byte-buffer encoding: " + reason);
        String path = lastOutputPath;
        try {
            releaseAllQuietly();
        } catch (Throwable ignored) {
        }
        if (path == null) {
            return failStart(reason);
        }
        return start(path, width, height, fps, bitRate, requestedCodec,
                lastWithAudio, lastAudioSampleRate, lastAudioChannels);
    }

    private String failStart(String message) {
        lastError = message;
        Log.e(TAG, "start failed: " + message);
        releaseAllQuietly();
        running = false;
        return message;
    }

    private String finishResult() {
        if (fatalError != null) {
            return fatalError;
        }
        if (encodedFrames <= 0L) {
            return "no video frames were encoded (submitted=" + submittedFrames
                    + ", dropped=" + droppedFrames + ")";
        }
        return null;
    }

    private void softError(String message) {
        lastError = message;
        Log.e(TAG, message);
    }

    private static void joinQuietly(Thread thread, long millis) {
        if (thread == null) {
            return;
        }
        try {
            thread.join(millis);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

    private static void safeRelease(MediaCodec codec) {
        if (codec == null) {
            return;
        }
        try {
            codec.stop();
        } catch (Throwable t) {
            // ignore
        }
        try {
            codec.release();
        } catch (Throwable t) {
            // ignore
        }
    }

    private static void safeRelease(AudioRecord record) {
        if (record == null) {
            return;
        }
        try {
            record.stop();
        } catch (Throwable t) {
            // ignore
        }
        try {
            record.release();
        } catch (Throwable t) {
            // ignore
        }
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

    private static String colorFormatOf(int format) {
        if (format == MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420SemiPlanar) {
            return "YUV420SemiPlanar(" + format + ")";
        }
        if (format == MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible) {
            return "YUV420Flexible(" + format + ")";
        }
        return String.valueOf(format);
    }
}
