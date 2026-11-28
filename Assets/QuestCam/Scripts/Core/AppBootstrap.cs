using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using QuestCam.UI;
using UnityEngine;

namespace QuestCam
{
    public enum AppMode { Photo, Video }

    /// <summary>Entry point: builds the XR rig, the camera system, the UI and wires everything.</summary>
    public partial class AppBootstrap : MonoBehaviour
    {
        public static AppBootstrap Instance { get; private set; }

        public AppSettings Settings { get; private set; }
        public AppUI UI { get; private set; }
        public OVRCameraRig Rig { get; private set; }
        public CameraSystem Cameras { get; private set; }
        public FrameComposer Composer { get; private set; }
        public StereoVideoRecorder Recorder { get; private set; }
        public PhotoCapture Photo { get; private set; }
        public AppMode Mode { get; private set; } = AppMode.Video;

        public const int PageSize = 6;

        private readonly List<GalleryItem> _items = new();
        private int _page;
        private GalleryItem _current;
        private Texture2D _currentPhoto;
        private List<Vector2Int> _resolutions = new();
        private int _resIndex;
        private Transform _uiAnchor;
        private Vector3 _panelDirection = Vector3.forward;
        private bool _initialized;
        private float _fpsTimer;
        private int _fpsFrames;
        private string _pendingCommand;
        private float _statusRefreshAt;

        private void Awake()
        {
            Instance = this;
            Settings = AppSettings.Load();
            _pendingCommand = ReadLaunchCommand();
        }

        private void Start()
        {
            BuildRig();
            BuildSystems();
            try
            {
                UI = AppUI.Create(this, Rig);
            }
            catch (Exception e)
            {
                Debug.LogError("[QuestCam] UI construction failed: " + e);
                throw;
            }
            RecenterPanel();
            BuildPointers();
            ApplySettingsToUi();

            Cameras.Ready += OnCamerasReady;
            Cameras.Failed += OnCamerasFailed;
            Recorder.Saved += OnVideoSaved;
            Recorder.Failed += OnRecorderFailed;

            ConfigureCameras();
            _initialized = true;

            if (!string.IsNullOrEmpty(_pendingCommand))
            {
                StartCoroutine(RunLaunchCommand(_pendingCommand));
            }
        }

        private void BuildRig()
        {
            var rigGo = new GameObject("OVRCameraRig");
            rigGo.transform.SetParent(transform, false);
            var manager = rigGo.AddComponent<OVRManager>();
            manager.trackingOriginType = OVRManager.TrackingOrigin.FloorLevel;
            manager.isInsightPassthroughEnabled = true;

            // Real world behind the HUD: passthrough as an underlay plus transparent cameras.
            var passthrough = rigGo.AddComponent<OVRPassthroughLayer>();
            passthrough.hidden = false;

            Rig = rigGo.AddComponent<OVRCameraRig>();

            foreach (var cam in new[] { Rig.centerEyeAnchor, Rig.leftEyeAnchor, Rig.rightEyeAnchor })
            {
                var camera = cam.GetComponent<Camera>();
                if (camera == null) continue;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                camera.nearClipPlane = 0.05f;
                camera.farClipPlane = 100f;
            }
        }

        private void BuildSystems()
        {
            var systems = new GameObject("Systems");
            systems.transform.SetParent(transform, false);

            Cameras = systems.AddComponent<CameraSystem>();
            Composer = systems.AddComponent<FrameComposer>();
            Composer.Settings = Settings;
            Recorder = systems.AddComponent<StereoVideoRecorder>();
            Recorder.Initialize(Composer, Settings);
            Photo = systems.AddComponent<PhotoCapture>();
        }

        private void BuildPointers()
        {
            var pointers = new GameObject("Pointers");
            pointers.transform.SetParent(transform, false);

            XrUiPointer.Create(pointers.transform, "Pointer_Right", OVRInput.Controller.RTouch, UI.Canvas, UI.EventCamera);
            XrUiPointer.Create(pointers.transform, "Pointer_Left", OVRInput.Controller.LTouch, UI.Canvas, UI.EventCamera);
            SetPointerAnchors();
        }

        private void SetPointerAnchors()
        {
            var pointers = GetComponentsInChildren<XrUiPointer>();
            foreach (var p in pointers)
            {
                if (p.name.Contains("Right")) p.SetAnchor(Rig.rightHandAnchor);
                else p.SetAnchor(Rig.leftHandAnchor);
            }
        }

        // The dock floats 1.15 m ahead and 12 cm below the eyes; the canvas is much bigger
        // than the dock, so the dock's anchor offset inside the canvas is compensated for.
        private const float DockDistance = 1.20f;
        private const float DockDrop = 0.30f;
        private const float WindowDistance = 1.65f;
        private const float CanvasMetresPerPixel = 0.0011f;
        private bool _windowOpen;
        private bool _snapCanvas = true;

        public void RecenterPanel()
        {
            _snapCanvas = true;
            _panelDirection = FlattenedForward();
            UpdateCanvasPlacement();
        }

        private Vector3 FlattenedForward()
        {
            var head = Rig.centerEyeAnchor;
            Vector3 forward = head.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            return forward.normalized;
        }

        private void UpdateCanvasPlacement()
        {
            if (UI == null || Rig == null) return;
            var head = Rig.centerEyeAnchor;
            Vector3 forward = FlattenedForward();
            var root = (RectTransform)UI.Canvas.transform;

            if (_windowOpen)
            {
                // Windows stay put (comfort); only jump in front again if the user turned away.
                if (!_snapCanvas && Vector3.Angle(forward, _panelDirection) < 50f) return;
                Vector3 windowPos = head.position + forward * WindowDistance;
                root.rotation = Quaternion.LookRotation(windowPos - head.position, Vector3.up);
                root.position = windowPos;
                _panelDirection = forward;
                _snapCanvas = false;
                return;
            }

            Vector3 dockCenter = head.position + forward * DockDistance + Vector3.up * -DockDrop;
            // Dock centre is (450 - 165) px above the canvas centre.
            float up = (450f - 165f) * CanvasMetresPerPixel;
            Vector3 targetPos = dockCenter + Vector3.up * up;
            Quaternion targetRot = Quaternion.LookRotation(dockCenter - head.position, Vector3.up);

            if (_snapCanvas)
            {
                root.position = targetPos;
                root.rotation = targetRot;
                _snapCanvas = false;
            }
            else
            {
                float f = 1f - Mathf.Exp(-Mathf.Max(0f, Time.deltaTime) * 9f);
                root.position = Vector3.Lerp(root.position, targetPos, f);
                root.rotation = Quaternion.Slerp(root.rotation, targetRot, f);
            }
            _panelDirection = forward;
        }

        /// <summary>Called by the UI when a window opens/closes so placement can switch modes.</summary>
        public void OnScreenChanged(bool windowOpen)
        {
            _windowOpen = windowOpen;
            _snapCanvas = true;
        }

        public void ToggleMode()
        {
            SetMode(Mode == AppMode.Photo ? AppMode.Video : AppMode.Photo);
        }

        private void ApplySettingsToUi()
        {
            UI.SetMicLabel(Settings.recordAudio);
            UI.SetStereoLabel(Settings.stereoPreview);
            UI.SetGridVisible(Settings.showGrid);
            UI.SetViewfinderVisible(Settings.showViewfinder);
            UI.RefreshSettings();
        }

        // --------------------------------------------------------------- camera

        private void ConfigureCameras()
        {
            _resolutions.Clear();
            UI.SetStatus("Запуск камеры…");
            Cameras.Configure(Settings);
        }

        private void ChangeLayout(StereoLayout layout)
        {
            bool changeStreams = layout.IsStereo() != Settings.layout.IsStereo();
            Settings.layout = layout;
            Settings.Save();
            if (changeStreams) ConfigureCameras();
            RefreshUi();
        }

        private void OnCamerasReady()
        {
            _resolutions = Cameras.GetSupportedResolutions();
            _resIndex = FindResolutionIndex(Cameras.EyeResolution);
            if (Settings.manualResolution && new Vector2Int(Settings.eyeWidth, Settings.eyeHeight) == CameraSystem.HighResolution
                && Cameras.EyeResolution != CameraSystem.HighResolution)
            {
                Settings.manualResolution = false;
                Settings.Save();
                UI.Toast($"Запрос 1728×1728: камера выдала {ResolutionLabel()}. Включено авто.", 5f);
            }
            UI.SetStatus(BuildStatusText());
            UI.SetPreviewLayout(Settings.layout, Cameras.EyeResolution);
            if (UI.Current == AppUI.Screen.Settings) UI.RefreshSettings();
        }

        private void OnCamerasFailed(string message)
        {
            UI.SetStatus("камера недоступна");
            UI.Toast(message, 6f);
        }

        private int FindResolutionIndex(Vector2Int res)
        {
            for (int i = 0; i < _resolutions.Count; i++)
            {
                if (_resolutions[i] == res) return i;
            }
            return Mathf.Max(0, _resolutions.Count - 1);
        }

        public string ResolutionLabel()
        {
            var res = Cameras != null && Cameras.EyeResolution != Vector2Int.zero
                ? Cameras.EyeResolution
                : new Vector2Int(Settings.eyeWidth, Settings.eyeHeight);
            return $"{res.x}×{res.y}";
        }

        private string BuildStatusText()
        {
            if (Cameras == null || !Cameras.IsReady) return "Запуск камеры…";
            return $"{Settings.layout.ShortLabel()}   ·   {ResolutionLabel()} на глаз" +
                   (Mode == AppMode.Video ? $"   ·   {Settings.captureFps} fps" : "");
        }

        // ----------------------------------------------------------------- loop

        private void Update()
        {
            if (!_initialized) return;

            HandleInput();
            UpdateCanvasPlacement();

            if (Cameras != null && Cameras.IsReady && Composer != null)
            {
                bool composed = Composer.Compose(Cameras.LeftTexture, Cameras.RightTexture, Cameras.EyeResolution,
                    Settings.layout, Settings.monoEye, Settings.flipSourceY, Settings.flipSourceX, false);
                if (composed && UI != null)
                {
                    UI.SetPreviewTexture(Composer.Composite);
                }
            }

            _fpsTimer += Time.unscaledDeltaTime;
            _fpsFrames++;
            if (_fpsTimer >= 2f)
            {
                Debug.Log($"[QuestCam] fps={_fpsFrames / _fpsTimer:F1} rec={Recorder != null && Recorder.IsRecording}");
                _fpsTimer = 0f;
                _fpsFrames = 0;
            }

            if (UI != null && Recorder != null)
            {
                UI.SetRecording(Recorder.IsRecording, Recorder.ElapsedSeconds);
                if (Time.realtimeSinceStartup > _statusRefreshAt)
                {
                    _statusRefreshAt = Time.realtimeSinceStartup + 1f;
                    if (Cameras != null && Cameras.IsReady) UI.SetStatus(BuildStatusText());
                }
            }
        }

        private void HandleInput()
        {
            if (OVRInput.GetDown(OVRInput.RawButton.A)) PrimaryAction();
            if (OVRInput.GetDown(OVRInput.RawButton.B)) CloseOverlay();
            if (OVRInput.GetDown(OVRInput.RawButton.X)) CycleLayout();
            if (OVRInput.GetDown(OVRInput.RawButton.Y)) OpenGallery();
            if (OVRInput.GetDown(OVRInput.RawButton.Start)) RecenterPanel();

            if (OVRInput.GetDown(OVRInput.RawButton.RThumbstickRight)) NextPage();
            if (OVRInput.GetDown(OVRInput.RawButton.RThumbstickLeft)) PrevPage();
        }

        // --------------------------------------------------------------- actions

        public void SetMode(AppMode mode)
        {
            if (Recorder.IsRecording) return;
            Mode = mode;
            UI.SetModeLabel(mode);
            UI.SetStatus(BuildStatusText());
        }

        public void PrimaryAction()
        {
            if (UI.Current == AppUI.Screen.Viewer)
            {
                TogglePlayback();
                return;
            }
            if (UI.Current != AppUI.Screen.Camera) return;
            if (Mode == AppMode.Photo) TakePhoto();
            else ToggleRecording();
        }

        private bool PrepareCapture()
        {
            if (Cameras.IsReady && Composer.Compose(Cameras.LeftTexture, Cameras.RightTexture, Cameras.EyeResolution,
                    Settings.layout, Settings.monoEye, Settings.flipSourceY, Settings.flipSourceX, false)) return true;
            UI.Toast("Кадр с камеры ещё не готов");
            return false;
        }

        public void TakePhoto()
        {
            if (Recorder.IsRecording)
            {
                UI.Toast("Идёт запись видео — сначала остановите её.");
                return;
            }
            if (!PrepareCapture()) return;
            Photo.Capture(Composer, Settings, Cameras,
                uri => UI.Toast("Фото сохранено в галерею"),
                error => UI.Toast(error, 4f));
        }

        public void ToggleRecording()
        {
            if (Recorder.IsRecording)
            {
                Recorder.StopRecording();
                return;
            }
            if (!PrepareCapture()) return;
            if (Recorder.StartRecording())
            {
                UI.SetRecording(true, 0f);
            }
            else
            {
                UI.Toast(Recorder.LastError, 5f);
            }
        }

        private void OnVideoSaved(string uri)
        {
            UI.Toast($"Видео сохранено · {Recorder.ElapsedSeconds:F0} с");
            if (UI.Current == AppUI.Screen.Gallery) OpenGallery();
        }

        private void OnRecorderFailed(string message)
        {
            UI.Toast(message, 6f);
            if (UI.Current == AppUI.Screen.Gallery) OpenGallery();
        }

        public void CycleLayout()
        {
            if (Recorder.IsRecording || Photo.IsBusy) return;
            ChangeLayout(Settings.layout.Next());
            UI.Toast(Settings.layout.DisplayName());
        }

        public void ToggleStereoToggle()
        {
            Settings.stereoPreview = !Settings.stereoPreview;
            Settings.Save();
            UI.SetStereoLabel(Settings.stereoPreview);
            UI.SetPreviewLayout(Settings.layout, Cameras != null && Cameras.EyeResolution != Vector2Int.zero ? Cameras.EyeResolution : new Vector2Int(Settings.eyeWidth, Settings.eyeHeight));
            UI.RefreshSettings();
        }

        public void ToggleMicrophone()
        {
            Settings.recordAudio = !Settings.recordAudio;
            Settings.Save();
            UI.SetMicLabel(Settings.recordAudio);
            UI.RefreshSettings();
        }

        public void ToggleSeparateEyes()
        {
            Settings.saveSeparateEyes = !Settings.saveSeparateEyes;
            Settings.Save();
            UI.RefreshSettings();
        }

        public void ToggleStereoMetadata()
        {
            Settings.writeStereoscopicMetadata = !Settings.writeStereoscopicMetadata;
            Settings.Save();
            UI.RefreshSettings();
        }

        public void CycleResolution()
        {
            if (_resolutions.Count == 0)
            {
                _resolutions = Cameras.GetSupportedResolutions();
                if (_resolutions.Count == 0)
                {
                    UI.Toast("Разрешения недоступны — камера ещё не готова.");
                    return;
                }
            }
            if (Recorder.IsRecording)
            {
                UI.Toast("Нельзя менять разрешение во время записи.");
                return;
            }

            _resIndex = (_resIndex + 1) % _resolutions.Count;
            var res = _resolutions[_resIndex];
            Settings.manualResolution = true;
            Settings.eyeWidth = res.x;
            Settings.eyeHeight = res.y;
            Settings.Save();
            UI.Toast($"Перезапуск камеры: {res.x}×{res.y}", 3f);
            ConfigureCameras();
            UI.RefreshSettings();
        }

        public void CycleFps()
        {
            Settings.captureFps = Settings.captureFps >= 60 ? 30 : 60;
            Settings.Save();
            UI.RefreshSettings();
            ConfigureCameras();
        }

        public void CycleCodec()
        {
            Settings.codec = Settings.codec == "hevc" ? "h264" : "hevc";
            Settings.Save();
            UI.RefreshSettings();
            UI.SetStatus(BuildStatusText());
        }

        public void CycleBitrate()
        {
            int[] steps = { 10, 15, 20, 25, 30, 40, 50, 60, 80 };
            int idx = Array.IndexOf(steps, Settings.bitrateMbps);
            idx = idx < 0 ? 4 : (idx + 1) % steps.Length;
            Settings.bitrateMbps = steps[idx];
            Settings.Save();
            UI.RefreshSettings();
        }

        public void CycleMaxClip()
        {
            int[] steps = { 0, 15, 30, 60, 120, 300 };
            int idx = Array.IndexOf(steps, Settings.maxClipSeconds);
            idx = idx < 0 ? 0 : (idx + 1) % steps.Length;
            Settings.maxClipSeconds = steps[idx];
            Settings.Save();
            UI.RefreshSettings();
        }

        public void ResetSettings()
        {
            Settings = new AppSettings();
            Settings.Save();
            Composer.Settings = Settings;
            Recorder.Initialize(Composer, Settings);
            ConfigureCameras();
            ApplySettingsToUi();
            UI.Toast("Настройки сброшены");
        }

        // --------------------------------------------------------------- screens

        public void OpenSettings()
        {
            if (!Recorder.IsRecording && !Photo.IsBusy) UI.ShowScreen(AppUI.Screen.Settings);
        }

        public void OpenGallery()
        {
            if (Recorder.IsRecording) return;
            UI.ShowScreen(AppUI.Screen.Gallery);
            StartCoroutine(LoadGalleryRoutine());
        }

        public void CloseOverlay()
        {
            if (UI != null && UI.IsDropdownOpen)
            {
                UI.HideDropdown();
                return;
            }
            if (Recorder.IsRecording && UI.Current == AppUI.Screen.Camera)
            {
                Recorder.StopRecording();
                return;
            }
            UI.ShowScreen(AppUI.Screen.Camera);
        }

        private IEnumerator LoadGalleryRoutine()
        {
            UI.ShowGalleryItems(_items, _page, PageSize);
            yield return null;

            var fresh = MediaStoreBridge.ListMedia();
            _items.Clear();
            _items.AddRange(fresh);
            int pages = Mathf.Max(1, Mathf.CeilToInt(_items.Count / (float)PageSize));
            _page = Mathf.Clamp(_page, 0, pages - 1);
            UI.ShowGalleryItems(_items, _page, PageSize);

            for (int i = 0; i < PageSize; i++)
            {
                int idx = _page * PageSize + i;
                if (idx >= _items.Count) break;
                _items[idx].EnsureThumbnail();
                UI.ShowGalleryItems(_items, _page, PageSize);
                yield return null;
            }
        }

        public void NextPage()
        {
            if (UI.Current != AppUI.Screen.Gallery) return;
            int pages = Mathf.Max(1, Mathf.CeilToInt(_items.Count / (float)PageSize));
            _page = (_page + 1) % pages;
            UI.ShowGalleryItems(_items, _page, PageSize);
        }

        public void PrevPage()
        {
            if (UI.Current != AppUI.Screen.Gallery) return;
            int pages = Mathf.Max(1, Mathf.CeilToInt(_items.Count / (float)PageSize));
            _page = (_page - 1 + pages) % pages;
            UI.ShowGalleryItems(_items, _page, PageSize);
        }

        public void SelectGalleryItem(int cellIndex)
        {
            int idx = _page * PageSize + cellIndex;
            if (idx < 0 || idx >= _items.Count) return;
            _current = _items[idx];

            if (_current.isVideo)
            {
                string path = MediaStoreBridge.CopyToCache(_current.uri);
                if (string.IsNullOrEmpty(path))
                {
                    UI.Toast("Не удалось открыть видео");
                    return;
                }
                UI.ShowVideoViewer(_current, path);
            }
            else
            {
                string path = MediaStoreBridge.CopyToCache(_current.uri);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    UI.Toast("Не удалось открыть фото");
                    return;
                }
                var bytes = File.ReadAllBytes(path);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!tex.LoadImage(bytes))
                {
                    UI.Toast("Не удалось прочитать фото");
                    return;
                }
                _currentPhoto = tex;
                UI.ShowPhotoViewer(_current, tex);
            }
        }

        public void ShareCurrent()
        {
            if (_current == null) return;
            MediaStoreBridge.Share(_current.uri, _current.isVideo);
        }

        public void DeleteCurrent()
        {
            if (_current == null) return;
            if (MediaStoreBridge.Delete(_current.uri))
            {
                UI.Toast("Удалено");
                UI.ShowScreen(AppUI.Screen.Gallery);
                StartCoroutine(LoadGalleryRoutine());
            }
            else
            {
                UI.Toast("Не удалось удалить");
            }
        }

        public void TogglePlayback() => UI.TogglePlayback();

        private void OnApplicationPause(bool paused)
        {
            // Never lose a clip: finalise it when the system pauses us (headset removed, etc.).
            if (paused && Recorder != null && Recorder.IsRecording)
            {
                Debug.Log("[QuestCam] App paused while recording - stopping clip");
                Recorder.StopRecording();
            }
            else if (!paused && _initialized)
            {
                // The headset pose changed while we were paused; keep the panel reachable.
                RecenterPanel();
            }
        }

        // -------------------------------------------------------------- launcher

        private static string ReadLaunchCommand()
        {
            if (Application.platform != RuntimePlatform.Android) return null;
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var intent = activity.Call<AndroidJavaObject>("getIntent");
                string cmd = intent.Call<string>("getStringExtra", "qc_cmd");
                Debug.Log($"[QuestCam] Launch command: {cmd ?? "(none)"}");
                return cmd;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] Launch command read failed: {e.Message}");
                return null;
            }
        }

        private IEnumerator RunLaunchCommand(string command)
        {
            yield return new WaitForSeconds(2f);
            if (command == "dump" || command == "selftest")
            {
                yield return StartCoroutine(SelfTest.Run(this, command == "selftest"));
            }
            else if (command == "record")
            {
                yield return StartCoroutine(SelfTest.RecordShortClip(this, 8f));
            }
            else if (command == "gallery")
            {
                yield return StartCoroutine(SelfTest.GalleryCheck(this));
            }
            else if (command == "bench")
            {
                yield return StartCoroutine(SelfTest.EncoderBenchmark(this, 6, 30));
            }
            else if (command == "photo")
            {
                yield return StartCoroutine(SelfTest.PhotoCheck(this));
            }
            else if (command == "probe")
            {
                yield return StartCoroutine(SelfTest.Probe(this));
            }
            else if (command == "ui")
            {
                yield return StartCoroutine(SelfTest.UiCheck(this));
            }
        }
    }
}
