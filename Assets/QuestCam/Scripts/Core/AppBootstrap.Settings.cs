using System;
using System.Collections.Generic;
using UnityEngine;

namespace QuestCam
{
    public partial class AppBootstrap
    {
        /// <summary>Rows for the settings screen (label + explicit choices), used by the dropdown UI.</summary>
        public List<SettingDescriptor> GetSettingDescriptors()
        {
            var list = new List<SettingDescriptor>();

            if (_resolutions.Count == 0 && Cameras != null)
            {
                _resolutions = Cameras.GetSupportedResolutions();
            }
            var resOptions = new List<string>();
            var resValues = new List<Vector2Int>();
            foreach (var r in _resolutions)
            {
                resOptions.Add($"{r.x} × {r.y}");
                resValues.Add(r);
            }
            int resCurrent = FindResolutionIndex(Cameras != null && Cameras.EyeResolution != Vector2Int.zero
                ? Cameras.EyeResolution
                : new Vector2Int(Settings.eyeWidth, Settings.eyeHeight));

            list.Add(new SettingDescriptor
            {
                Label = "Разрешение на глаз",
                Options = resOptions.Count > 0 ? resOptions.ToArray() : new[] { "нет данных" },
                Current = resCurrent,
                Apply = i =>
                {
                    if (i < 0 || i >= resValues.Count) return;
                    var res = resValues[i];
                    Settings.eyeWidth = res.x;
                    Settings.eyeHeight = res.y;
                    Settings.Save();
                    if (Recorder.IsRecording) Recorder.StopRecording();
                    Cameras.Rebuild(res, Settings.captureFps);
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Частота кадров",
                Options = new[] { "30 fps", "60 fps" },
                Current = Settings.captureFps >= 60 ? 1 : 0,
                Apply = i =>
                {
                    Settings.captureFps = i == 1 ? 60 : 30;
                    Settings.Save();
                    if (Recorder.IsRecording) Recorder.StopRecording();
                    if (Cameras.IsReady)
                        Cameras.Rebuild(new Vector2Int(Settings.eyeWidth, Settings.eyeHeight), Settings.captureFps);
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Кодек",
                Options = new[] { "HEVC (H.265)", "H.264" },
                Current = Settings.codec == "h264" ? 1 : 0,
                Apply = i =>
                {
                    Settings.codec = i == 1 ? "h264" : "hevc";
                    Settings.Save();
                    RefreshUi();
                },
            });

            int[] bitrates = { 10, 15, 20, 25, 30, 40, 50, 60, 80 };
            var bitrateLabels = new string[bitrates.Length];
            for (int i = 0; i < bitrates.Length; i++) bitrateLabels[i] = $"{bitrates[i]} Мбит/с";
            list.Add(new SettingDescriptor
            {
                Label = "Битрейт",
                Options = bitrateLabels,
                Current = Mathf.Max(0, Array.IndexOf(bitrates, Settings.bitrateMbps)),
                Apply = i =>
                {
                    Settings.bitrateMbps = bitrates[Mathf.Clamp(i, 0, bitrates.Length - 1)];
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Стерео-раскладка",
                Options = new[] { "Обычный 2D", "Стерео SBS (горизонт.)", "Стерео OU (вертик.)" },
                Current = (int)Settings.layout,
                Apply = i =>
                {
                    Settings.layout = (StereoLayout)Mathf.Clamp(i, 0, 2);
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Микрофон",
                Options = new[] { "Включён", "Выключен" },
                Current = Settings.recordAudio ? 0 : 1,
                Apply = i =>
                {
                    Settings.recordAudio = i == 0;
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Видоискатель на экране",
                Options = new[] { "Показывать", "Скрыть" },
                Current = Settings.showViewfinder ? 0 : 1,
                Apply = i =>
                {
                    Settings.showViewfinder = i == 0;
                    Settings.Save();
                    if (UI != null && !UI.WindowOpen) UI.SetViewfinderVisible(Settings.showViewfinder);
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "3D-превью на глаза",
                Options = new[] { "Включено", "Выключено" },
                Current = Settings.stereoPreview ? 0 : 1,
                Apply = i =>
                {
                    Settings.stereoPreview = i == 0;
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Отдельные L/R кадры",
                Options = new[] { "Сохранять", "Не сохранять" },
                Current = Settings.saveSeparateEyes ? 0 : 1,
                Apply = i =>
                {
                    Settings.saveSeparateEyes = i == 0;
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "3D-метаданные в MP4",
                Options = new[] { "Писать st3d", "Не писать" },
                Current = Settings.writeStereoscopicMetadata ? 0 : 1,
                Apply = i =>
                {
                    Settings.writeStereoscopicMetadata = i == 0;
                    Settings.Save();
                    RefreshUi();
                },
            });

            int[] clips = { 0, 15, 30, 60, 120, 300 };
            var clipLabels = new[] { "Без ограничения", "15 секунд", "30 секунд", "1 минута", "2 минуты", "5 минут" };
            list.Add(new SettingDescriptor
            {
                Label = "Лимит клипа",
                Options = clipLabels,
                Current = Mathf.Max(0, Array.IndexOf(clips, Settings.maxClipSeconds)),
                Apply = i =>
                {
                    Settings.maxClipSeconds = clips[Mathf.Clamp(i, 0, clips.Length - 1)];
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Ориентация камеры",
                Options = new[] { "Нормальная", "Перевернуть по Y", "Перевернуть по X", "Оба" },
                Current = (Settings.flipSourceY ? 1 : 0) + (Settings.flipSourceX ? 2 : 0),
                Apply = i =>
                {
                    Settings.flipSourceY = i == 1 || i == 3;
                    Settings.flipSourceX = i == 2 || i == 3;
                    Settings.Save();
                    RefreshUi();
                },
            });

            list.Add(new SettingDescriptor
            {
                Label = "Панель управления",
                Options = new[] { "Вернуть перед собой" },
                Current = 0,
                Apply = _ => RecenterPanel(),
            });

            return list;
        }

        private void RefreshUi()
        {
            if (UI == null) return;
            UI.SetLayoutLabel(Settings.layout);
            UI.SetMicLabel(Settings.recordAudio);
            UI.SetStereoLabel(Settings.stereoPreview);
            UI.SetGridVisible(Settings.showGrid);
            UI.SetStatus(BuildStatusText());
            UI.SetPreviewLayout(Settings.layout, Cameras != null && Cameras.EyeResolution != Vector2Int.zero
                ? Cameras.EyeResolution
                : new Vector2Int(Settings.eyeWidth, Settings.eyeHeight));
            UI.RefreshSettings();
        }
    }
}
