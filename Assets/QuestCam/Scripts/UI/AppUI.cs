using System;
using System.Collections.Generic;
using QuestCam;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace QuestCam.UI
{
    /// <summary>
    /// Two-level UI: a slim always-on dock (mode, resolution, record, gallery, settings) floating
    /// in front of the user, plus centered windows for settings, gallery and the viewer.
    /// Nothing but the dock is drawn during shooting so the passthrough view stays clean.
    /// </summary>
    public partial class AppUI : MonoBehaviour
    {
        public enum Screen { Camera, Settings, Gallery, Viewer }

        public AppBootstrap App;
        public Canvas Canvas { get; private set; }
        public Camera EventCamera { get; private set; }
        public Screen Current { get; private set; } = Screen.Camera;
        public bool WindowOpen => Current != Screen.Camera;

        // dock
        private Text _modeText;
        private Text _resText;
        private Text _recTimer;
        private RectTransform _dockIdle;
        private RectTransform _dockRecording;
        private RectTransform _recDot;
        private Image _recordBg;
        private Text _recordGlyph;
        private Text _status;
        private Text _toast;
        private Text _hint;

        // optional viewfinder
        private GameObject _viewfinderRoot;
        private RawImage _preview;
        private Material _previewMat;
        private AspectRatioFitter _previewFitter;
        private GameObject _gridOverlay;
        private AspectRatioFitter _gridFitter;
        private RawImage _gridRaw;

        // windows
        private RectTransform _cameraPanel;
        private RectTransform _settingsPanel;
        private RectTransform _galleryPanel;
        private RectTransform _viewerPanel;
        private RectTransform _galleryGrid;
        private Text _galleryPageLabel;
        private readonly List<Button> _galleryCells = new();
        private readonly List<RawImage> _galleryImages = new();

        private RawImage _viewerImage;
        private AspectRatioFitter _viewerFitter;
        private Text _viewerTitle;
        private VideoPlayer _videoPlayer;
        private RenderTexture _videoRt;
        private Material _viewerMat;

        private float _toastUntil;
        private static readonly Vector2 CanvasSize = new(1400f, 900f);

        public static AppUI Create(AppBootstrap app, OVRCameraRig rig)
        {
            var go = new GameObject("QuestCam_UI");
            var ui = go.AddComponent<AppUI>();
            ui.App = app;
            ui.EventCamera = rig != null ? rig.centerEyeAnchor.GetComponent<Camera>() : Camera.main;
            ui.Build();
            return ui;
        }

        private void Build()
        {
            var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(GraphicRaycaster), typeof(CanvasScaler));
            canvasGo.transform.SetParent(transform, false);
            Canvas = canvasGo.GetComponent<Canvas>();
            Canvas.renderMode = RenderMode.WorldSpace;
            Canvas.worldCamera = EventCamera;
            Canvas.sortingOrder = 10;

            var canvasRt = (RectTransform)canvasGo.transform;
            canvasRt.sizeDelta = CanvasSize;
            canvasRt.localScale = Vector3.one * 0.0011f;
            canvasGo.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 1f;

            var root = (RectTransform)canvasGo.transform;

            BuildDock(root);
            BuildViewfinder(root);
            BuildSettingsScreen(root);   // AppUI.Settings.cs
            BuildGalleryScreen(root);
            BuildViewerScreen(root);

            var toast = UiKit.CreateText("Toast", root, "", 26, TextAnchor.MiddleCenter, UiKit.ColorText);
            UiKit.SetAnchoredRect(toast.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 300f), new Vector2(1100f, 50f));
            toast.gameObject.SetActive(false);
            _toast = toast;

            ShowScreen(Screen.Camera);
            SetLayerRecursively(canvasGo, 5);
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform)
            {
                SetLayerRecursively(child.gameObject, layer);
            }
        }

        // ------------------------------------------------------------------ dock

        private void BuildDock(RectTransform root)
        {
            _cameraPanel = UiKit.CreateRect("DockRoot", root);
            UiKit.SetAnchoredRect(_cameraPanel, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 40f), new Vector2(1140f, 210f));

            // ---------- idle dock ----------
            _dockIdle = UiKit.CreateRect("Idle", _cameraPanel);
            UiKit.Stretch(_dockIdle);

            var pill = UiKit.CreateRoundedPanel("Pill", _dockIdle, new Color(0.05f, 0.06f, 0.08f, 0.55f), 48);
            UiKit.SetAnchoredRect(pill, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 0f), new Vector2(1100f, 132f));

            _status = UiKit.CreateText("Status", _dockIdle, "запуск камеры…", 24, TextAnchor.MiddleCenter,
                new Color(1f, 1f, 1f, 0.72f));
            UiKit.SetAnchoredRect(_status.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -18f), new Vector2(1100f, 40f));

            var mode = UiKit.CreateRoundedButton("Mode", pill, "ВИДЕО", 28,
                () => App.ToggleMode(), new Color(1f, 1f, 1f, 0.10f), 34);
            UiKit.SetAnchoredRect((RectTransform)mode.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(18f, 0f), new Vector2(190f, 86f));
            _modeText = mode.GetComponentInChildren<Text>();

            var res = UiKit.CreateRoundedButton("Res", pill, "1280×1280", 25, () => App.OpenSettings(),
                new Color(1f, 1f, 1f, 0.07f), 34);
            UiKit.SetAnchoredRect((RectTransform)res.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(218f, 0f), new Vector2(250f, 86f));
            _resText = res.GetComponentInChildren<Text>();

            var record = UiKit.CreateRoundedButton("Record", pill, "●", 44, () => App.PrimaryAction(),
                new Color(0.93f, 0.24f, 0.28f, 1f), 60);
            UiKit.SetAnchoredRect((RectTransform)record.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 0f), new Vector2(96f, 96f));
            _recordBg = record.GetComponent<Image>();
            _recordGlyph = record.GetComponentInChildren<Text>();

            var gallery = UiKit.CreateRoundedButton("Gallery", pill, "◈  Галерея", 24,
                () => App.OpenGallery(), new Color(1f, 1f, 1f, 0.07f), 34);
            UiKit.SetAnchoredRect((RectTransform)gallery.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-236f, 0f), new Vector2(220f, 86f));

            var settings = UiKit.CreateRoundedButton("Settings", pill, "⚙  Настройки", 24,
                () => App.OpenSettings(), new Color(1f, 1f, 1f, 0.07f), 34);
            UiKit.SetAnchoredRect((RectTransform)settings.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-18f, 0f), new Vector2(210f, 86f));

            _hint = UiKit.CreateText("Hint", _dockIdle, "", 19, TextAnchor.MiddleCenter,
                new Color(1f, 1f, 1f, 0.45f));
            UiKit.SetAnchoredRect(_hint.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 6f), new Vector2(1100f, 30f));

            // ---------- recording dock: timer + small stop only ----------
            _dockRecording = UiKit.CreateRect("Recording", _cameraPanel);
            UiKit.Stretch(_dockRecording);

            var recPill = UiKit.CreateRoundedPanel("RecPill", _dockRecording, new Color(0.05f, 0.06f, 0.08f, 0.55f), 44);
            UiKit.SetAnchoredRect(recPill, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 0f), new Vector2(330f, 116f));

            _recDot = UiKit.CreateRoundedPanel("RecDot", recPill, UiKit.ColorDanger, 9);
            UiKit.SetAnchoredRect(_recDot, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(28f, 0f), new Vector2(20f, 20f));

            _recTimer = UiKit.CreateText("Timer", recPill, "00:00", 34, TextAnchor.MiddleLeft, UiKit.ColorText);
            UiKit.SetAnchoredRect(_recTimer.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(60f, 0f), new Vector2(150f, 50f));

            var stop = UiKit.CreateRoundedButton("Stop", recPill, "■", 34, () => App.PrimaryAction(),
                new Color(0.93f, 0.24f, 0.28f, 1f), 26);
            UiKit.SetAnchoredRect((RectTransform)stop.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-18f, 0f), new Vector2(80f, 80f));

            _dockRecording.gameObject.SetActive(false);
        }

        private void BuildViewfinder(RectTransform root)
        {
            _viewfinderRoot = UiKit.CreateRect("Viewfinder", root).gameObject;
            UiKit.SetAnchoredRect((RectTransform)_viewfinderRoot.transform, new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 320f), new Vector2(1100f, 560f));

            var previewBg = UiKit.CreatePanel("Bg", _viewfinderRoot.transform, new Color(0f, 0f, 0f, 0.35f));
            UiKit.Stretch(previewBg.rectTransform);
            previewBg.rectTransform.gameObject.AddComponent<RectMask2D>();

            var previewRt = UiKit.CreateRect("Preview", previewBg.transform);
            UiKit.Stretch(previewRt, 6f, 6f, 6f, 6f);
            _preview = previewRt.gameObject.AddComponent<RawImage>();
            _preview.raycastTarget = false;
            _previewMat = new Material(Shader.Find("QuestCam/StereoPreview"));
            _preview.material = _previewMat;
            _previewFitter = previewRt.gameObject.AddComponent<AspectRatioFitter>();
            _previewFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            _previewFitter.aspectRatio = 2f;

            var gridRt = UiKit.CreateRect("Grid", previewBg.transform);
            UiKit.Stretch(gridRt, 6f, 6f, 6f, 6f);
            var gridImage = gridRt.gameObject.AddComponent<RawImage>();
            gridImage.raycastTarget = false;
            gridImage.texture = BuildGridTexture();
            gridImage.color = new Color(1f, 1f, 1f, 0.20f);
            _gridFitter = gridRt.gameObject.AddComponent<AspectRatioFitter>();
            _gridFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            _gridFitter.aspectRatio = 2f;
            _gridOverlay = gridRt.gameObject;
            _gridRaw = gridImage;
            _gridOverlay.SetActive(false);
            _viewfinderRoot.SetActive(false);
        }

        public void SetViewfinderVisible(bool visible)
        {
            if (_viewfinderRoot != null) _viewfinderRoot.SetActive(visible);
        }

        // --------------------------------------------------------------- gallery

        private void BuildGalleryScreen(RectTransform root)
        {
            _galleryPanel = UiKit.CreateRect("GalleryPanel", root);
            UiKit.Stretch(_galleryPanel);

            var bg = UiKit.CreateRoundedPanel("Bg", _galleryPanel, UiKit.ColorBg, 36);
            UiKit.Stretch(bg);

            var title = UiKit.CreateText("Title", _galleryPanel, "<b>Галерея</b>", 38, TextAnchor.MiddleLeft);
            UiKit.SetAnchoredRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(36f, -40f), new Vector2(600f, 60f));

            var back = UiKit.CreateRoundedButton("Back", _galleryPanel, "← Назад", 26, () => App.CloseOverlay(),
                UiKit.ColorPanelAlt, 26);
            UiKit.SetAnchoredRect((RectTransform)back.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-36f, -40f), new Vector2(190f, 62f));

            var prev = UiKit.CreateRoundedButton("Prev", _galleryPanel, "◀", 28, () => App.PrevPage(),
                UiKit.ColorPanel, 24);
            UiKit.SetAnchoredRect((RectTransform)prev.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(28f, 0f), new Vector2(64f, 150f));

            var next = UiKit.CreateRoundedButton("Next", _galleryPanel, "▶", 28, () => App.NextPage(),
                UiKit.ColorPanel, 24);
            UiKit.SetAnchoredRect((RectTransform)next.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-28f, 0f), new Vector2(64f, 150f));

            _galleryPageLabel = UiKit.CreateText("Page", _galleryPanel, "", 24, TextAnchor.MiddleCenter,
                UiKit.ColorTextDim);
            UiKit.SetAnchoredRect(_galleryPageLabel.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 24f), new Vector2(500f, 36f));

            _galleryGrid = UiKit.CreateRect("Grid", _galleryPanel);
            UiKit.SetAnchor(_galleryGrid, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(110f, 76f),
                new Vector2(-110f, -110f));

            for (int i = 0; i < 6; i++)
            {
                int index = i;
                var cell = UiKit.CreateRoundedButton($"Cell{i}", _galleryGrid, "", 20,
                    () => App.SelectGalleryItem(index), UiKit.ColorPanel, 22);
                var rt = (RectTransform)cell.transform;
                float col = i % 3;
                float row = i / 3;
                rt.anchorMin = new Vector2(col / 3f, 1f - (row + 1) / 2f);
                rt.anchorMax = new Vector2((col + 1) / 3f, 1f - row / 2f);
                rt.offsetMin = new Vector2(10f, 10f);
                rt.offsetMax = new Vector2(-10f, -10f);

                var img = UiKit.CreateRect("Thumb", rt);
                UiKit.Stretch(img, 8f, 8f, 8f, 42f);
                var raw = img.gameObject.AddComponent<RawImage>();
                raw.raycastTarget = false;
                _galleryImages.Add(raw);

                var caption = cell.GetComponentInChildren<Text>();
                UiKit.Stretch(caption.rectTransform, 10f, 4f, 10f, 4f);
                caption.alignment = TextAnchor.UpperLeft;
                caption.fontSize = 17;
                caption.horizontalOverflow = HorizontalWrapMode.Wrap;
                caption.verticalOverflow = VerticalWrapMode.Truncate;

                cell.gameObject.SetActive(false);
                _galleryCells.Add(cell);
            }

            _galleryPanel.gameObject.SetActive(false);
        }

        public void ShowGalleryItems(IReadOnlyList<GalleryItem> items, int page, int pageSize)
        {
            for (int i = 0; i < _galleryCells.Count; i++)
            {
                int itemIndex = page * pageSize + i;
                bool has = itemIndex < items.Count;
                _galleryCells[i].gameObject.SetActive(has);
                if (!has)
                {
                    _galleryImages[i].texture = null;
                    continue;
                }
                var item = items[itemIndex];
                _galleryImages[i].texture = item.Thumbnail;
                _galleryImages[i].color = item.Thumbnail != null ? Color.white : new Color(1f, 1f, 1f, 0.12f);
                var caption = _galleryCells[i].GetComponentInChildren<Text>();
                if (caption != null)
                    caption.text = $"{item.LayoutTag}  {item.width}×{item.height}\n{item.Caption}";
            }
            int pages = Mathf.Max(1, Mathf.CeilToInt(items.Count / (float)pageSize));
            _galleryPageLabel.text = items.Count == 0
                ? "Пока пусто — снимите первое фото или видео"
                : $"Страница {page + 1} из {pages}  ·  всего {items.Count}";
        }

        // ---------------------------------------------------------------- viewer

        private void BuildViewerScreen(RectTransform root)
        {
            _viewerPanel = UiKit.CreateRect("ViewerPanel", root);
            UiKit.Stretch(_viewerPanel);

            var bg = UiKit.CreateRoundedPanel("Bg", _viewerPanel, new Color(0.02f, 0.02f, 0.025f, 0.97f), 36);
            UiKit.Stretch(bg);

            var imgRt = UiKit.CreateRect("Image", _viewerPanel);
            UiKit.SetAnchor(imgRt, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(40f, 130f),
                new Vector2(-40f, -90f));
            _viewerImage = imgRt.gameObject.AddComponent<RawImage>();
            _viewerImage.raycastTarget = false;
            _viewerMat = new Material(Shader.Find("QuestCam/StereoPreview"));
            _viewerImage.material = _viewerMat;
            _viewerFitter = imgRt.gameObject.AddComponent<AspectRatioFitter>();
            _viewerFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            _viewerFitter.aspectRatio = 2f;

            _viewerTitle = UiKit.CreateText("Title", _viewerPanel, "", 26, TextAnchor.MiddleLeft);
            UiKit.SetAnchoredRect(_viewerTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(40f, -40f), new Vector2(900f, 50f));

            var back = UiKit.CreateRoundedButton("Back", _viewerPanel, "← Назад", 26, () => App.CloseOverlay(),
                UiKit.ColorPanelAlt, 26);
            UiKit.SetAnchoredRect((RectTransform)back.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-40f, -40f), new Vector2(180f, 60f));

            var share = UiKit.CreateRoundedButton("Share", _viewerPanel, "Поделиться", 26, () => App.ShareCurrent(),
                UiKit.ColorAccent, 26);
            UiKit.SetAnchoredRect((RectTransform)share.transform, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(40f, 30f), new Vector2(260f, 66f));

            var del = UiKit.CreateRoundedButton("Delete", _viewerPanel, "Удалить", 26, () => App.DeleteCurrent(),
                UiKit.ColorDanger, 26);
            UiKit.SetAnchoredRect((RectTransform)del.transform, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(320f, 30f), new Vector2(220f, 66f));

            var play = UiKit.CreateRoundedButton("Play", _viewerPanel, "▶ / ❚❚", 26, () => App.TogglePlayback(),
                UiKit.ColorPanelAlt, 26);
            UiKit.SetAnchoredRect((RectTransform)play.transform, new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-40f, 30f), new Vector2(220f, 66f));

            var stereo = UiKit.CreateRoundedButton("StereoView", _viewerPanel, "3D", 26,
                () => App.ToggleStereoToggle(), UiKit.ColorPanelAlt, 26);
            UiKit.SetAnchoredRect((RectTransform)stereo.transform, new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-280f, 30f), new Vector2(160f, 66f));

            _viewerPanel.gameObject.SetActive(false);
        }

        public void ShowPhotoViewer(GalleryItem item, Texture2D texture)
        {
            StopVideo();
            _viewerTitle.text = item.name;
            _viewerImage.texture = texture;
            if (_viewerMat != null) _viewerMat.SetFloat("_DecodeSRGB", 1f);
            if (_viewerFitter != null)
                _viewerFitter.aspectRatio = texture != null && texture.height > 0
                    ? (float)texture.width / texture.height
                    : 2f;
            UpdateViewerMaterial(item);
            ShowScreen(Screen.Viewer);
        }

        public void ShowVideoViewer(GalleryItem item, string localPath)
        {
            StopVideo();
            _viewerTitle.text = item.name;

            int w = Mathf.Max(2, item.width);
            int h = Mathf.Max(2, item.height);
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32,
                QualitySettings.activeColorSpace == ColorSpace.Linear
                    ? RenderTextureReadWrite.sRGB
                    : RenderTextureReadWrite.Linear);
            rt.Create();
            _videoRt = rt;

            _videoPlayer = gameObject.AddComponent<VideoPlayer>();
            _videoPlayer.playOnAwake = false;
            _videoPlayer.isLooping = true;
            _videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            _videoPlayer.targetTexture = rt;
            _videoPlayer.audioOutputMode = VideoAudioOutputMode.Direct;
            _videoPlayer.url = localPath;
            _videoPlayer.Prepare();
            _videoPlayer.prepareCompleted += _ => _videoPlayer.Play();
            _videoPlayer.Play();

            _viewerImage.texture = rt;
            if (_viewerMat != null) _viewerMat.SetFloat("_DecodeSRGB", 0f);
            if (_viewerFitter != null) _viewerFitter.aspectRatio = (float)w / h;
            UpdateViewerMaterial(item);
            ShowScreen(Screen.Viewer);
        }

        private void UpdateViewerMaterial(GalleryItem item)
        {
            if (_viewerMat == null) return;
            float layout = 0f;
            if (item != null)
            {
                if (item.name.Contains("SBS")) layout = 1f;
                else if (item.name.Contains("OU")) layout = 2f;
            }
            _viewerMat.SetFloat("_Layout", layout);
            _viewerMat.SetFloat("_Stereo", App != null && App.Settings.stereoPreview ? 1f : 0f);
        }

        public void TogglePlayback()
        {
            if (_videoPlayer == null) return;
            if (_videoPlayer.isPlaying) _videoPlayer.Pause();
            else _videoPlayer.Play();
        }

        public void StopVideo()
        {
            if (_videoPlayer != null)
            {
                try { _videoPlayer.Stop(); } catch { }
                Destroy(_videoPlayer);
                _videoPlayer = null;
            }
            if (_videoRt != null)
            {
                _videoRt.Release();
                Destroy(_videoRt);
                _videoRt = null;
            }
        }

        // ----------------------------------------------------------------- misc

        public void ShowScreen(Screen screen)
        {
            Current = screen;
            bool window = screen != Screen.Camera;
            if (_cameraPanel != null) _cameraPanel.gameObject.SetActive(!window);
            if (_settingsPanel != null) _settingsPanel.gameObject.SetActive(screen == Screen.Settings);
            if (_galleryPanel != null) _galleryPanel.gameObject.SetActive(screen == Screen.Gallery);
            if (_viewerPanel != null) _viewerPanel.gameObject.SetActive(screen == Screen.Viewer);
            if (window) SetViewfinderVisible(false);
            else SetViewfinderVisible(App != null && App.Settings.showViewfinder);
            if (screen != Screen.Viewer) StopVideo();
            if (screen == Screen.Settings) RefreshSettings();
            Canvas.sortingOrder = screen == Screen.Viewer ? 11 : 10;
            if (App != null) App.OnScreenChanged(window);
        }

        public void SetPreviewTexture(Texture texture)
        {
            if (_preview != null) _preview.texture = texture;
        }

        public void SetPreviewLayout(StereoLayout layout, Vector2Int eyeResolution)
        {
            if (_previewMat != null)
            {
                _previewMat.SetFloat("_Layout", (float)(int)layout);
                _previewMat.SetFloat("_Stereo", App != null && App.Settings.stereoPreview ? 1f : 0f);
            }
            if (_previewFitter != null) _previewFitter.aspectRatio = layout.Aspect(eyeResolution);
            if (_gridRaw != null)
            {
                int columns = layout == StereoLayout.SideBySide ? 6 : 3;
                int rows = layout == StereoLayout.TopBottom ? 6 : 3;
                _gridRaw.uvRect = new Rect(0f, 0f, columns, rows);
            }
            if (_gridFitter != null) _gridFitter.aspectRatio = layout.Aspect(eyeResolution);
        }

        public void SetStatus(string text)
        {
            if (_status != null) _status.text = text;
        }

        public void SetHint(string text)
        {
            if (_hint != null) _hint.text = text;
        }

        public void SetRecording(bool recording, float seconds)
        {
            if (_dockIdle != null) _dockIdle.gameObject.SetActive(!recording);
            if (_dockRecording != null) _dockRecording.gameObject.SetActive(recording);

            if (_recordGlyph != null) _recordGlyph.text = recording ? "■" : "●";
            if (_recordBg != null)
                _recordBg.color = recording ? new Color(0.55f, 0.12f, 0.14f, 1f) : new Color(0.93f, 0.24f, 0.28f, 1f);

            if (_recTimer != null && recording) _recTimer.text = FormatTime(seconds);
            if (_recDot != null && _dockRecording != null)
                _recDot.gameObject.SetActive(recording && App != null && App.Settings.showRecIndicator);
        }

        public void SetModeLabel(AppMode mode)
        {
            if (_modeText != null) _modeText.text = mode == AppMode.Photo ? "ФОТО" : "ВИДЕО";
        }

        public void SetLayoutLabel(StereoLayout layout)
        {
            if (_resText != null)
            {
                _resText.text = $"{App.ResolutionLabel()}  {layout.ShortLabel()}";
            }
        }

        public void SetMicLabel(bool on)
        {
            // mic state is shown in the status line, not as a separate dock chip
        }

        public void SetStereoLabel(bool on) { }

        public void Toast(string message, float seconds = 2.5f)
        {
            if (_toast == null) return;
            _toast.text = message;
            _toast.gameObject.SetActive(true);
            _toastUntil = Time.realtimeSinceStartup + seconds;
        }

        public void SetGridVisible(bool visible)
        {
            if (_gridOverlay != null) _gridOverlay.SetActive(visible);
        }

        private void Update()
        {
            if (_toast != null && _toast.gameObject.activeSelf && Time.realtimeSinceStartup > _toastUntil)
                _toast.gameObject.SetActive(false);
        }

        private static string FormatTime(float seconds)
        {
            var t = TimeSpan.FromSeconds(Mathf.Max(0f, seconds));
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
                : $"{t.Minutes:00}:{t.Seconds:00}";
        }

        private static Texture2D BuildGridTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                name = "QuestCam_Grid",
            };
            var pixels = new Color32[size * size];
            var line = new Color32(255, 255, 255, 255);
            var clear = new Color32(255, 255, 255, 0);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool onLine = x < 2 || y < 2;
                    pixels[y * size + x] = onLine ? line : clear;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false);
            return tex;
        }
    }
}
