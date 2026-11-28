using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;

namespace QuestCam
{
    /// <summary>
    /// Headless verification helpers, triggered with
    ///   adb shell am start -n com.questcam.app/com.unity3d.player.UnityPlayerActivity --es qc_cmd selftest
    /// Results land in /sdcard/Android/data/com.questcam.app/files/selftest/ and in logcat.
    /// </summary>
    public static class SelfTest
    {
        private static string Dir => Path.Combine(Application.persistentDataPath, "selftest");

        public static IEnumerator Run(AppBootstrap app, bool full)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            Log("SELFTEST start");

            float deadline = Time.realtimeSinceStartup + 30f;
            while (app.Cameras != null && !app.Cameras.IsReady && Time.realtimeSinceStartup < deadline)
                yield return null;

            bool ready = app.Cameras != null && app.Cameras.IsReady;
            sb.AppendLine($"camerasReady={ready}");
            sb.AppendLine($"cameraState={(app.Cameras != null ? app.Cameras.Current.ToString() : "null")}");
            if (app.Cameras != null && app.Cameras.IsReady)
            {
                sb.AppendLine($"eyeResolution={app.Cameras.EyeResolution.x}x{app.Cameras.EyeResolution.y}");
                var activeCamera = app.Cameras.Left != null ? app.Cameras.Left : app.Cameras.Right;
                sb.AppendLine($"intrinsics={activeCamera.Intrinsics.FocalLength.x:F1},{activeCamera.Intrinsics.FocalLength.y:F1} pp={activeCamera.Intrinsics.PrincipalPoint.x:F1},{activeCamera.Intrinsics.PrincipalPoint.y:F1}");
                var supported = app.Cameras.GetSupportedResolutions();
                var list = new StringBuilder();
                foreach (var r in supported) list.Append($"{r.x}x{r.y} ");
                sb.AppendLine($"supported={list}");
            }
            else
            {
                sb.AppendLine($"error={(app.Cameras != null ? app.Cameras.LastError : "no camera system")}");
            }

            Log($"SELFTEST cameras ready={ready}");

            if (ready)
            {
                // Let a few frames arrive so the composite is filled.
                yield return new WaitForSeconds(1.5f);
                if (app.Cameras.LeftTexture != null) DumpTexture(app.Cameras.LeftTexture, "left.png", sb);
                if (app.Cameras.RightTexture != null) DumpTexture(app.Cameras.RightTexture, "right.png", sb);
                DumpTexture(app.Composer.Composite, "composite.png", sb);
                sb.AppendLine($"compositeSize={app.Composer.FrameSize.x}x{app.Composer.FrameSize.y}");
                sb.AppendLine($"layout={app.Settings.layout}");
                DumpUi(app, sb);
            }

            if (full && ready)
            {
                Log("SELFTEST starting recording");
                bool saved = false;
                string savedUri = null;
                void OnSaved(string uri) { saved = true; savedUri = uri; }
                app.Recorder.Saved += OnSaved;
                if (app.Recorder.StartRecording())
                {
                    yield return new WaitForSeconds(8f);
                    app.Recorder.StopRecording();
                    float waitUntil = Time.realtimeSinceStartup + 20f;
                    while (!saved && Time.realtimeSinceStartup < waitUntil) yield return null;
                }
                app.Recorder.Saved -= OnSaved;
                sb.AppendLine($"videoSaved={saved}");
                sb.AppendLine($"videoUri={savedUri}");
                sb.AppendLine($"encodedFrames={app.Recorder.EncodedFrames}");
                sb.AppendLine($"droppedFrames={app.Recorder.DroppedFrames}");
                sb.AppendLine($"recorderError={app.Recorder.LastError}");
                Log($"SELFTEST video saved={saved} uri={savedUri} frames={app.Recorder.EncodedFrames} dropped={app.Recorder.DroppedFrames} err={app.Recorder.LastError}");

                if (saved && !string.IsNullOrEmpty(savedUri))
                {
                    var path = MediaStoreBridge.CopyToCache(savedUri);
                    sb.AppendLine($"cachedPath={path}");
                    if (!string.IsNullOrEmpty(path))
                    {
                        sb.AppendLine($"cachedSize={(File.Exists(path) ? new FileInfo(path).Length : -1)}");
                    }
                }
            }

            File.WriteAllText(Path.Combine(Dir, "selftest.txt"), sb.ToString());
            Log("SELFTEST done\n" + sb);
        }

        public static IEnumerator RecordShortClip(AppBootstrap app, float seconds)
        {
            Directory.CreateDirectory(Dir);
            float deadline = Time.realtimeSinceStartup + 30f;
            while (!app.Cameras.IsReady && Time.realtimeSinceStartup < deadline) yield return null;
            if (!app.Cameras.IsReady)
            {
                Log("SELFTEST record: cameras not ready");
                yield break;
            }
            bool saved = false;
            string uri = null;
            void OnSaved(string u) { saved = true; uri = u; }
            app.Recorder.Saved += OnSaved;
            if (app.Recorder.StartRecording())
            {
                Log($"SELFTEST record: started ({app.Composer.FrameSize.x}x{app.Composer.FrameSize.y})");
                yield return new WaitForSeconds(1.5f);
                try
                {
                    var ui = new StringBuilder();
                    DumpUi(app, ui, "recording.png");
                    File.WriteAllText(Path.Combine(Dir, "recording.txt"), ui.ToString());
                }
                catch (Exception e)
                {
                    Log("recording UI dump failed: " + e.Message);
                }
                yield return new WaitForSeconds(Mathf.Max(0f, seconds - 1.5f));
                app.Recorder.StopRecording();
                float until = Time.realtimeSinceStartup + 25f;
                while (!saved && Time.realtimeSinceStartup < until) yield return null;
            }
            app.Recorder.Saved -= OnSaved;
            if (saved && !string.IsNullOrEmpty(uri))
            {
                string cached = MediaStoreBridge.CopyToCache(uri);
                if (!string.IsNullOrEmpty(cached))
                {
                    string brightness = "n/a";
                    try
                    {
                        using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                        using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                        using var helper = new AndroidJavaClass("com.questcam.MediaStoreHelper");
                        brightness = helper.CallStatic<string>("getVideoBrightness", activity, cached, 500000L);
                    }
                    catch (Exception e)
                    {
                        brightness = "error " + e.Message;
                    }
                    Log($"SELFTEST record: frame check {brightness}");
                    File.WriteAllText(Path.Combine(Dir, "video-check.txt"), brightness);
                }
            }
            Log($"SELFTEST record: saved={saved} uri={uri} frames={app.Recorder.EncodedFrames} err={app.Recorder.LastError}");
        }

        private static void DumpTexture(Texture source, string fileName, StringBuilder sb)
        {
            if (source == null)
            {
                sb.AppendLine($"{fileName}=null");
                return;
            }
            try
            {
                int w = source.width, h = source.height;
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                // Flip vertically: render targets are bottom-up, PNG viewers expect top-down.
                Graphics.Blit(source, rt, new Vector2(1f, -1f), new Vector2(0f, 1f));
                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply(false);
                RenderTexture.active = previous;

                string path = Path.Combine(Dir, fileName);
                File.WriteAllBytes(path, tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);
                RenderTexture.ReleaseTemporary(rt);
                sb.AppendLine($"{fileName}={w}x{h} ok");
            }
            catch (Exception e)
            {
                sb.AppendLine($"{fileName}=error {e.Message}");
                Log($"SELFTEST dump {fileName} failed: {e}");
            }
        }

        public static IEnumerator GalleryCheck(AppBootstrap app)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            Log("GALLERYCHECK start");
            app.OpenGallery();
            yield return new WaitForSeconds(6f);
            DumpUi(app, sb, "gallery.png");

            var items = MediaStoreBridge.ListMedia();
            sb.AppendLine($"items={items.Count}");
            int thumbOk = 0;
            foreach (var item in items)
            {
                var thumb = item.EnsureThumbnail();
                if (thumb != null) thumbOk++;
                sb.AppendLine($"item name={item.name} video={item.isVideo} size={item.size} dur={item.durationMs} " +
                              $"{item.width}x{item.height} thumb={(thumb != null)}");
            }
            sb.AppendLine($"thumbnails={thumbOk}/{items.Count}");

            // Open the newest item in the viewer and screenshot that too.
            if (items.Count > 0)
            {
                app.SelectGalleryItem(0);
                yield return new WaitForSeconds(4f);
                DumpUi(app, sb, "viewer.png");
                sb.AppendLine("viewer-dumped");
            }

            File.WriteAllText(Path.Combine(Dir, "gallery.txt"), sb.ToString());
            Log("GALLERYCHECK done\n" + sb);
        }

        /// <summary>
        /// Encoder-only throughput test: pushes synthetic NV12 frames at a fixed rate with no
        /// camera and no GPU readback, so it isolates MediaCodec performance.
        /// </summary>
        public static IEnumerator EncoderBenchmark(AppBootstrap app, int seconds, int fps)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            Log("BENCH start");

            int w = 2560, h = 1280;
            var bridge = new Mp4RecorderBridge();
            string path = Path.Combine(Application.temporaryCachePath, "bench.mp4");
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            string error = bridge.Start(path, w, h, fps, 30_000_000, "hevc", false, 48000, 1);
            sb.AppendLine($"startError={error}");
            sb.AppendLine($"encoder={bridge.EncoderName}");
            Log($"BENCH encoder={bridge.EncoderName} startError={error}");
            if (!string.IsNullOrEmpty(error))
            {
                File.WriteAllText(Path.Combine(Dir, "bench.txt"), sb.ToString());
                yield break;
            }

            var frame = new byte[w * h * 3 / 2];
            // moving gradient so the encoder cannot just copy one wasted frame
            for (int i = 0; i < frame.Length; i++) frame[i] = (byte)((i * 7) & 0xFF);

            long frameUs = 1_000_000L / Mathf.Max(1, fps);
            double start = Time.realtimeSinceStartupAsDouble;
            int total = seconds * fps;
            double pushMsTotal = 0;
            int pushCount = 0;
            for (int i = 0; i < total; i++)
            {
                frame[i % frame.Length] = (byte)(i & 0xFF);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bridge.PushDirect(frame, i * frameUs, i % (fps * 2) == 0);
                pushMsTotal += sw.Elapsed.TotalMilliseconds;
                pushCount++;
                double target = start + (i + 1) * (double)frameUs / 1_000_000.0;
                while (Time.realtimeSinceStartupAsDouble < target) yield return null;
            }
            double elapsed = Time.realtimeSinceStartupAsDouble - start;
            string finishError = bridge.Finish();
            long encoded = bridge.EncodedFrames;
            long dropped = bridge.DroppedFrames;
            bridge.Dispose();

            sb.AppendLine($"targetFrames={total} elapsed={elapsed:F2}s");
            sb.AppendLine($"muxed={encoded} dropped={dropped} encFps={(encoded / Mathf.Max(0.01f, (float)elapsed)):F1}");
            sb.AppendLine($"avgPushMs={(pushMsTotal / Mathf.Max(1, pushCount)):F1} frames={pushCount}");
            sb.AppendLine($"unityFpsAtEnd={(1f / Mathf.Max(0.0001f, Time.unscaledDeltaTime)):F1}");
            sb.AppendLine($"finishError={finishError}");
            File.WriteAllText(Path.Combine(Dir, "bench.txt"), sb.ToString());
            Log("BENCH done\n" + sb);
        }

        public static IEnumerator PhotoCheck(AppBootstrap app)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            Log("PHOTOCHECK start");

            float deadline = Time.realtimeSinceStartup + 30f;
            while (!app.Cameras.IsReady && Time.realtimeSinceStartup < deadline) yield return null;
            yield return new WaitForSeconds(1.5f);

            string uri = null;
            string error = null;
            app.Photo.Capture(app.Composer, app.Settings, app.Cameras, u => uri = u, e => error = e);
            float until = Time.realtimeSinceStartup + 20f;
            while (uri == null && error == null && Time.realtimeSinceStartup < until) yield return null;

            sb.AppendLine($"photoUri={uri}");
            sb.AppendLine($"photoError={error}");

            var items = MediaStoreBridge.ListMedia();
            sb.AppendLine($"mediaCount={items.Count}");
            foreach (var item in items) sb.AppendLine($"media {item.name} video={item.isVideo} {item.width}x{item.height}");

            if (items.Count > 0)
            {
                MediaStoreBridge.Share(items[0].uri, items[0].isVideo);
                sb.AppendLine($"shared={items[0].name}");
            }

            File.WriteAllText(Path.Combine(Dir, "photo.txt"), sb.ToString());
            Log("PHOTOCHECK done\n" + sb);
        }

        public static IEnumerator Probe(AppBootstrap app)
        {
            Directory.CreateDirectory(Dir);
            yield return null;
            string json = "{\"error\":\"platform\"}";
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var probe = new AndroidJavaClass("com.questcam.CameraProbe");
                json = probe.CallStatic<string>("probe", activity);
            }
            catch (Exception e)
            {
                json = "{\"error\":\"" + e.Message + "\"}";
                Log("probe failed: " + e);
            }
            File.WriteAllText(Path.Combine(Dir, "probe.json"), json);
            Log("PROBE " + json);
        }

        public static IEnumerator UiCheck(AppBootstrap app)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            Log("UICHECK start");
            yield return new WaitForSeconds(1f);
            DumpUi(app, sb, "camera.png");

            app.OpenSettings();
            yield return new WaitForSeconds(2f);
            DumpUi(app, sb, "settings.png");

            app.UI.ShowDropdownForRow(0);
            yield return new WaitForSeconds(1.5f);
            DumpUi(app, sb, "dropdown.png");

            app.UI.HideDropdown();
            app.CloseOverlay();
            yield return new WaitForSeconds(0.5f);

            File.WriteAllText(Path.Combine(Dir, "ui.txt"), sb.ToString());
            Log("UICHECK done\n" + sb);
        }

        private static void DumpUi(AppBootstrap app, StringBuilder sb, string fileName = "ui.png")
        {
            try
            {
                if (app.UI == null || app.UI.Canvas == null)
                {
                    sb.AppendLine($"{fileName}=no canvas");
                    return;
                }
                var panel = app.UI.Canvas.transform;
                var camGo = new GameObject("UiDumpCamera");
                var cam = camGo.AddComponent<Camera>();
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f);
                cam.cullingMask = 1 << 5;
                cam.fieldOfView = 55f;
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 100f;
                cam.allowHDR = false;
                cam.allowMSAA = false;

                Vector3 camPos = panel.position - panel.forward * 1.15f;
                camGo.transform.position = camPos;
                camGo.transform.rotation = Quaternion.LookRotation((panel.position - camPos).normalized, Vector3.up);

                var rt = RenderTexture.GetTemporary(1400, 900, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                cam.Render();

                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(1400, 900, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, 1400, 900), 0, 0);
                tex.Apply(false);
                RenderTexture.active = prev;

                File.WriteAllBytes(Path.Combine(Dir, fileName), tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(camGo);
                sb.AppendLine($"{fileName}=ok");
            }
            catch (Exception e)
            {
                sb.AppendLine($"{fileName}=error {e.Message}");
                Log($"SELFTEST dump ui failed: {e}");
            }
        }

        private static void Log(string message)
        {
            Debug.Log($"[QuestCam][SELFTEST] {message}");
        }
    }
}
