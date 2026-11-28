package com.questcam;

import android.opengl.EGL14;
import android.opengl.EGLConfig;
import android.opengl.EGLContext;
import android.opengl.EGLDisplay;
import android.opengl.EGLExt;
import android.opengl.EGLSurface;
import android.opengl.GLES20;
import android.util.Log;
import android.view.Surface;

import java.nio.ByteBuffer;

/**
 * Renders an NV12 frame into the encoder's input Surface with EGL/GLES2.
 *
 * Byte-buffer input to the Qualcomm C2 encoder only manages ~10 fps at 2560x1280 because the
 * frame has to travel through the CPU path inside the codec. Rendering into the codec Surface
 * instead lets the hardware encoder take the frame as a normal GPU texture, which is what it is
 * built for.
 *
 * All calls must happen on a single thread that owns the context.
 */
final class EglRenderer {
    private static final String TAG = "QuestCamEgl";

    private static final String VERTEX_SHADER =
            "attribute vec2 aPos;\n" +
            "attribute vec2 aTex;\n" +
            "varying vec2 vTex;\n" +
            "void main() {\n" +
            "    vTex = aTex;\n" +
            "    gl_Position = vec4(aPos, 0.0, 1.0);\n" +
            "}\n";

    private static final String FRAGMENT_SHADER =
            "precision mediump float;\n" +
            "varying vec2 vTex;\n" +
            "uniform sampler2D uTexY;\n" +
            "uniform sampler2D uTexUV;\n" +
            "void main() {\n" +
            "    float y = texture2D(uTexY, vTex).r;\n" +
            "    vec2 uv = texture2D(uTexUV, vTex).ra;\n" +
            "    float yy = 1.164383 * (y - 0.0625);\n" +
            "    float cb = uv.x - 0.5;\n" +
            "    float cr = uv.y - 0.5;\n" +
            "    vec3 rgb = vec3(yy + 1.596027 * cr,\n" +
            "                    yy - 0.391762 * cb - 0.812968 * cr,\n" +
            "                    yy + 2.017232 * cb);\n" +
            "    gl_FragColor = vec4(clamp(rgb, 0.0, 1.0), 1.0);\n" +
            "}\n";

    private EGLDisplay display = EGL14.EGL_NO_DISPLAY;
    private EGLContext context = EGL14.EGL_NO_CONTEXT;
    private EGLSurface surface = EGL14.EGL_NO_SURFACE;
    private int program;
    private int texY;
    private int texUV;
    private int aPos;
    private int aTex;
    private int uTexY;
    private int uTexUV;
    private int width;
    private int height;
    private ByteBuffer upload;
    private int quadBuffer;
    private boolean loggedFirstFrame;
    private boolean flipY = true;

    boolean init(Surface encoderSurface, int frameWidth, int frameHeight, boolean flipVertically) {
        width = frameWidth;
        height = frameHeight;
        flipY = flipVertically;
        try {
            display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
            int[] version = new int[2];
            if (!EGL14.eglInitialize(display, version, 0, version, 1)) {
                return fail("eglInitialize failed");
            }

            int[] configAttrs = {
                    EGL14.EGL_RED_SIZE, 8,
                    EGL14.EGL_GREEN_SIZE, 8,
                    EGL14.EGL_BLUE_SIZE, 8,
                    EGL14.EGL_ALPHA_SIZE, 8,
                    EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
                    EGL14.EGL_SURFACE_TYPE, EGL14.EGL_WINDOW_BIT,
                    EGL14.EGL_NONE,
            };
            EGLConfig[] configs = new EGLConfig[1];
            int[] numConfigs = new int[1];
            if (!EGL14.eglChooseConfig(display, configAttrs, 0, configs, 0, 1, numConfigs, 0)
                    || numConfigs[0] <= 0) {
                return fail("no suitable EGL config");
            }

            int[] contextAttrs = {EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE};
            context = EGL14.eglCreateContext(display, configs[0], EGL14.EGL_NO_CONTEXT, contextAttrs, 0);
            if (context == EGL14.EGL_NO_CONTEXT) {
                return fail("eglCreateContext failed");
            }

            int[] surfaceAttrs = {EGL14.EGL_NONE};
            surface = EGL14.eglCreateWindowSurface(display, configs[0], encoderSurface, surfaceAttrs, 0);
            if (surface == EGL14.EGL_NO_SURFACE) {
                return fail("eglCreateWindowSurface failed");
            }

            if (!EGL14.eglMakeCurrent(display, surface, surface, context)) {
                return fail("eglMakeCurrent failed");
            }

            program = buildProgram();
            if (program == 0) return false;

            aPos = GLES20.glGetAttribLocation(program, "aPos");
            aTex = GLES20.glGetAttribLocation(program, "aTex");
            uTexY = GLES20.glGetUniformLocation(program, "uTexY");
            uTexUV = GLES20.glGetUniformLocation(program, "uTexUV");

            texY = createTexture(width, height, GLES20.GL_LUMINANCE);
            texUV = createTexture(width / 2, height / 2, GLES20.GL_LUMINANCE_ALPHA);
            int texErr = GLES20.glGetError();
            if (texErr != 0) {
                Log.e(TAG, "texture creation glError=0x" + Integer.toHexString(texErr));
            }

            upload = ByteBuffer.allocateDirect(width * height * 3 / 2);

            // One interleaved quad: pos.xy, tex.xy per vertex, drawn as a triangle strip.
            float[] quad = buildQuad();
            java.nio.FloatBuffer fb = java.nio.ByteBuffer
                    .allocateDirect(quad.length * 4)
                    .order(java.nio.ByteOrder.nativeOrder())
                    .asFloatBuffer();
            fb.put(quad).position(0);
            int[] buffers = new int[1];
            GLES20.glGenBuffers(1, buffers, 0);
            quadBuffer = buffers[0];
            int uploadErr = GLES20.glGetError();
            if (uploadErr != 0 && !loggedFirstFrame) {
                Log.e(TAG, "texture upload glError=0x" + Integer.toHexString(uploadErr));
            }
            GLES20.glBindBuffer(GLES20.GL_ARRAY_BUFFER, quadBuffer);
            GLES20.glBufferData(GLES20.GL_ARRAY_BUFFER, quad.length * 4, fb, GLES20.GL_STATIC_DRAW);
            GLES20.glBindBuffer(GLES20.GL_ARRAY_BUFFER, 0);
            GLES20.glViewport(0, 0, width, height);
            GLES20.glDisable(GLES20.GL_BLEND);
            GLES20.glDisable(GLES20.GL_DEPTH_TEST);
            Log.i(TAG, "EGL renderer ready " + width + "x" + height + " flip=" + flipY);
            // The renderer is used from the encoder thread, so drop the context here and make
            // it current again on whichever thread calls render().
            EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT);
            return true;
        } catch (Throwable t) {
            return fail("init failed: " + t);
        }
    }

    private boolean fail(String message) {
        Log.e(TAG, message);
        release();
        return false;
    }

    /** Uploads an NV12 frame and draws it into the encoder surface with the given timestamp. */
    boolean render(byte[] nv12, long ptsUs) {
        if (display == EGL14.EGL_NO_DISPLAY || surface == EGL14.EGL_NO_SURFACE) return false;
        try {
            if (!EGL14.eglMakeCurrent(display, surface, surface, context)) {
                Log.e(TAG, "eglMakeCurrent failed on render thread");
                return false;
            }
            upload.clear();
            upload.put(nv12, 0, width * height * 3 / 2);
            upload.position(0);

            GLES20.glPixelStorei(GLES20.GL_UNPACK_ALIGNMENT, 1);

            // Y plane
            upload.position(0);
            upload.limit(width * height);
            GLES20.glActiveTexture(GLES20.GL_TEXTURE0);
            GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, texY);
            GLES20.glTexSubImage2D(GLES20.GL_TEXTURE_2D, 0, 0, 0, width, height,
                    GLES20.GL_LUMINANCE, GLES20.GL_UNSIGNED_BYTE, upload);

            // interleaved CbCr plane as luminance-alpha
            upload.position(width * height);
            upload.limit(width * height * 3 / 2);
            GLES20.glActiveTexture(GLES20.GL_TEXTURE1);
            GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, texUV);
            GLES20.glTexSubImage2D(GLES20.GL_TEXTURE_2D, 0, 0, 0, width / 2, height / 2,
                    GLES20.GL_LUMINANCE_ALPHA, GLES20.GL_UNSIGNED_BYTE, upload);
            upload.clear();

            GLES20.glUseProgram(program);
            GLES20.glUniform1i(uTexY, 0);
            GLES20.glUniform1i(uTexUV, 1);
            GLES20.glViewport(0, 0, width, height);
            GLES20.glClearColor(0f, 0f, 0f, 1f);
            GLES20.glClear(GLES20.GL_COLOR_BUFFER_BIT);

            GLES20.glBindBuffer(GLES20.GL_ARRAY_BUFFER, quadBuffer);
            GLES20.glEnableVertexAttribArray(aPos);
            GLES20.glVertexAttribPointer(aPos, 2, GLES20.GL_FLOAT, false, 16, 0);
            GLES20.glEnableVertexAttribArray(aTex);
            GLES20.glVertexAttribPointer(aTex, 2, GLES20.GL_FLOAT, false, 16, 8);
            GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4);
            GLES20.glDisableVertexAttribArray(aPos);
            GLES20.glDisableVertexAttribArray(aTex);
            GLES20.glBindBuffer(GLES20.GL_ARRAY_BUFFER, 0);

            EGLExt.eglPresentationTimeANDROID(display, surface, Math.max(0L, ptsUs) * 1000L);
            boolean swapped = EGL14.eglSwapBuffers(display, surface);
            if (swapped && !loggedFirstFrame) {
                loggedFirstFrame = true;
                int err = GLES20.glGetError();
                Log.i(TAG, "first frame drawn, glError=0x" + Integer.toHexString(err)
                        + " aPos=" + aPos + " aTex=" + aTex + " texY=" + texY + " texUV=" + texUV);
            }
            return swapped;
        } catch (Throwable t) {
            Log.e(TAG, "render failed: " + t);
            return false;
        }
    }

    private float[] buildQuad() {
        // positions (triangle strip) and matching texture coordinates
        float v0 = flipY ? 1f : 0f;
        float v1 = flipY ? 0f : 1f;
        return new float[]{
                -1f, -1f, 0f, v0,
                1f, -1f, 1f, v0,
                -1f, 1f, 0f, v1,
                1f, 1f, 1f, v1,
        };
    }

    private int createTexture(int w, int h, int format) {
        int[] textures = new int[1];
        GLES20.glGenTextures(1, textures, 0);
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, textures[0]);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, format, w, h, 0, format,
                GLES20.GL_UNSIGNED_BYTE, null);
        return textures[0];
    }

    private int buildProgram() {
        int vs = compile(GLES20.GL_VERTEX_SHADER, VERTEX_SHADER);
        int fs = compile(GLES20.GL_FRAGMENT_SHADER, FRAGMENT_SHADER);
        if (vs == 0 || fs == 0) return 0;
        int prog = GLES20.glCreateProgram();
        GLES20.glAttachShader(prog, vs);
        GLES20.glAttachShader(prog, fs);
        GLES20.glLinkProgram(prog);
        int[] status = new int[1];
        GLES20.glGetProgramiv(prog, GLES20.GL_LINK_STATUS, status, 0);
        GLES20.glDeleteShader(vs);
        GLES20.glDeleteShader(fs);
        if (status[0] != GLES20.GL_TRUE) {
            Log.e(TAG, "link failed: " + GLES20.glGetProgramInfoLog(prog));
            GLES20.glDeleteProgram(prog);
            return 0;
        }
        return prog;
    }

    private int compile(int type, String source) {
        int shader = GLES20.glCreateShader(type);
        GLES20.glShaderSource(shader, source);
        GLES20.glCompileShader(shader);
        int[] status = new int[1];
        GLES20.glGetShaderiv(shader, GLES20.GL_COMPILE_STATUS, status, 0);
        if (status[0] != GLES20.GL_TRUE) {
            Log.e(TAG, "compile failed: " + GLES20.glGetShaderInfoLog(shader));
            GLES20.glDeleteShader(shader);
            return 0;
        }
        return shader;
    }

    void release() {
        try {
            if (display != EGL14.EGL_NO_DISPLAY) {
                EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE,
                        EGL14.EGL_NO_CONTEXT);
                if (surface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(display, surface);
                if (context != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(display, context);
                EGL14.eglTerminate(display);
            }
        } catch (Throwable t) {
            Log.w(TAG, "release failed: " + t);
        }
        display = EGL14.EGL_NO_DISPLAY;
        context = EGL14.EGL_NO_CONTEXT;
        surface = EGL14.EGL_NO_SURFACE;
        if (quadBuffer != 0) {
            try { GLES20.glDeleteBuffers(1, new int[]{quadBuffer}, 0); } catch (Throwable t) { }
            quadBuffer = 0;
        }
        program = 0;
        upload = null;
        loggedFirstFrame = false;
    }
}
