using System;
using UnityEngine;

namespace QuestCam
{
    /// <summary>One captured item as returned by MediaStore.</summary>
    [Serializable]
    public class GalleryItem
    {
        public string uri;
        public string name;
        public string mime;
        public long size;
        public long dateAdded;
        public long durationMs;
        public int width;
        public int height;
        public bool isVideo;

        [NonSerialized] private Texture2D _thumb;
        [NonSerialized] private bool _thumbRequested;

        public Texture2D Thumbnail => _thumb;

        public TimeSpan Duration => TimeSpan.FromMilliseconds(durationMs);

        public string Caption
        {
            get
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(dateAdded).LocalDateTime;
                string kind = isVideo ? $"{durationMs / 1000.0:F1} с" : $"{width}×{height}";
                return $"{dt:dd.MM HH:mm}  ·  {kind}";
            }
        }

        /// <summary>Short layout tag derived from the file name written by the recorder.</summary>
        public string LayoutTag
        {
            get
            {
                if (name.Contains("SBS")) return "SBS";
                if (name.Contains("OU")) return "OU";
                if (name.Contains("2D")) return "2D";
                return isVideo ? "видео" : "фото";
            }
        }

        /// <summary>Loads the thumbnail lazily (blocking; call from a coroutine).</summary>
        public Texture2D EnsureThumbnail()
        {
            if (_thumb != null) return _thumb;
            if (_thumbRequested) return null;
            _thumbRequested = true;
            try
            {
                string path = MediaStoreBridge.CreateThumbnail(uri, isVideo ? Math.Min(1_000_000L, durationMs * 500) : 0);
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
                var bytes = System.IO.File.ReadAllBytes(path);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (tex.LoadImage(bytes))
                {
                    tex.wrapMode = TextureWrapMode.Clamp;
                    _thumb = tex;
                    return _thumb;
                }
                UnityEngine.Object.Destroy(tex);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] thumbnail load failed: {e.Message}");
            }
            return null;
        }
    }
}
