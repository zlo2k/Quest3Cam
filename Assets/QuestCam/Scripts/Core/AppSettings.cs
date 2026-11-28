using System;
using System.IO;
using UnityEngine;

namespace QuestCam
{
    /// <summary>Persisted application settings (JSON in Application.persistentDataPath).</summary>
    [Serializable]
    public class AppSettings
    {
        public int version = 3;

        // --- capture ---
        // Requested first, actual value comes from CameraSystem.EyeResolution (the PCA layer
        // falls back to the closest supported size for the same aspect ratio).
        public bool manualResolution;
        public int eyeWidth = 1728;
        public int eyeHeight = 1728;
        public int captureFps = 30;
        public int bitrateMbps = 30;
        public string codec = "hevc";           // "hevc" | "h264"
        public int jpegQuality = 92;

        // --- stereo ---
        public StereoLayout layout = StereoLayout.SideBySide;
        public int monoEye = 0;                 // 0 = left, 1 = right (used by Mono layout)
        public bool writeStereoscopicMetadata = true;
        public bool saveSeparateEyes = false;

        // --- audio ---
        public bool recordAudio = true;
        public int audioSampleRate = 48000;
        public int audioChannels = 1;

        // --- preview / ui ---
        public bool stereoPreview = false;      // show L/R to eyes instead of the packed frame
        public bool showViewfinder = false;     // floating preview panel above the dock
        public bool showGrid = true;
        public bool showRecIndicator = true;
        public bool flipSourceY = false;        // empirical: PCA texture orientation
        public bool flipSourceX = false;
        public float uiScale = 1f;

        // --- misc ---
        public int maxClipSeconds = 0;          // 0 = unlimited

        public static string FilePath => Path.Combine(Application.persistentDataPath, "questcam_settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    var loaded = JsonUtility.FromJson<AppSettings>(json);
                    if (loaded != null)
                    {
                        if (loaded.version < 2)
                        {
                            // v1 defaulted to whatever the user had cycled to; reset capture
                            // settings so a fresh install requests the best available size.
                            loaded.eyeWidth = 1728;
                            loaded.eyeHeight = 1728;
                            loaded.captureFps = 30;
                            loaded.bitrateMbps = 30;
                            loaded.layout = StereoLayout.SideBySide;
                            loaded.version = 2;
                        }
                        if (loaded.version < 3)
                        {
                            loaded.manualResolution = loaded.eyeWidth != 1728 || loaded.eyeHeight != 1728;
                            loaded.version = 3;
                        }
                        loaded.Sanitize();
                        return loaded;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] Failed to load settings: {e.Message}");
            }
            var fresh = new AppSettings();
            fresh.Sanitize();
            return fresh;
        }

        public void Save()
        {
            try
            {
                Sanitize();
                File.WriteAllText(FilePath, JsonUtility.ToJson(this, true));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] Failed to save settings: {e.Message}");
            }
        }

        public void Sanitize()
        {
            eyeWidth = Mathf.Clamp(eyeWidth, 320, 4096);
            eyeHeight = Mathf.Clamp(eyeHeight, 240, 4096);
            captureFps = Mathf.Clamp(captureFps, 15, 60);
            bitrateMbps = Mathf.Clamp(bitrateMbps, 5, 120);
            if (codec != "hevc" && codec != "h264") codec = "hevc";
            jpegQuality = Mathf.Clamp(jpegQuality, 50, 100);
            audioSampleRate = audioSampleRate == 44100 ? 44100 : 48000;
            audioChannels = Mathf.Clamp(audioChannels, 1, 2);
            monoEye = Mathf.Clamp(monoEye, 0, 1);
            uiScale = Mathf.Clamp(uiScale, 0.7f, 1.5f);
        }

        public AppSettings Clone() => (AppSettings)MemberwiseClone();
    }
}
