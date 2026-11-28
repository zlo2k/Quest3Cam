using System;
using System.Collections.Generic;
using UnityEngine;

namespace QuestCam
{
    /// <summary>Bridge to com.questcam.MediaStoreHelper (save / list / share / delete / thumbnails).</summary>
    public static class MediaStoreBridge
    {
        private static AndroidJavaClass _helper;
        private static AndroidJavaObject _activity;
        private static bool _initFailed;

        private static bool Ensure()
        {
            if (_helper != null) return true;
            if (_initFailed) return false;
            if (Application.platform != RuntimePlatform.Android)
            {
                _initFailed = true;
                return false;
            }
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                _activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                _helper = new AndroidJavaClass("com.questcam.MediaStoreHelper");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] MediaStoreHelper unavailable: {e.Message}");
                _initFailed = true;
                return false;
            }
        }

        public static string PublishVideo(string filePath, string displayName)
        {
            if (!Ensure()) return null;
            try { return _helper.CallStatic<string>("publishVideo", _activity, filePath, displayName); }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] publishVideo failed: {e.Message}");
                return null;
            }
        }

        public static string PublishImage(byte[] jpeg, string displayName)
        {
            if (!Ensure()) return null;
            try { return _helper.CallStatic<string>("publishImage", _activity, jpeg, displayName); }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] publishImage failed: {e.Message}");
                return null;
            }
        }

        [Serializable]
        private class ItemList { public List<GalleryItem> items = new(); }

        public static List<GalleryItem> ListMedia()
        {
            var result = new List<GalleryItem>();
            if (!Ensure()) return result;
            try
            {
                string json = _helper.CallStatic<string>("listMedia", _activity);
                if (string.IsNullOrEmpty(json)) return result;
                var wrapped = JsonUtility.FromJson<ItemList>("{\"items\":" + json + "}");
                if (wrapped?.items != null) result.AddRange(wrapped.items);
            }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] listMedia failed: {e.Message}");
            }
            return result;
        }

        public static void Share(string uri, bool isVideo)
        {
            if (!Ensure() || string.IsNullOrEmpty(uri)) return;
            try
            {
                _helper.CallStatic<string>("share", _activity, uri, isVideo ? "video/mp4" : "image/jpeg",
                    isVideo ? "Поделиться видео" : "Поделиться фото");
            }
            catch (Exception e) { Debug.LogError($"[QuestCam] share failed: {e.Message}"); }
        }

        public static bool Delete(string uri)
        {
            if (!Ensure() || string.IsNullOrEmpty(uri)) return false;
            try { return _helper.CallStatic<string>("deleteMedia", _activity, uri) == "ok"; }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] delete failed: {e.Message}");
                return false;
            }
        }

        /// <summary>Renders a thumbnail JPEG into cache and returns its local path (or null).</summary>
        public static string CreateThumbnail(string uri, long frameTimeUs)
        {
            if (!Ensure() || string.IsNullOrEmpty(uri)) return null;
            try
            {
                string dir = System.IO.Path.Combine(Application.temporaryCachePath, "thumbs");
                System.IO.Directory.CreateDirectory(dir);
                string outPath = System.IO.Path.Combine(dir,
                    Math.Abs(uri.GetHashCode()).ToString("X8") + "_" + frameTimeUs + ".jpg");
                if (System.IO.File.Exists(outPath)) return outPath;
                string res = _helper.CallStatic<string>("createThumbnail", _activity, uri, outPath, frameTimeUs);
                return res == "ok" ? outPath : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] thumbnail failed: {e.Message}");
                return null;
            }
        }

        /// <summary>Copies a content:// uri into the app cache and returns the local file path.</summary>
        public static string CopyToCache(string uri)
        {
            if (!Ensure() || string.IsNullOrEmpty(uri)) return null;
            try
            {
                string dir = System.IO.Path.Combine(Application.temporaryCachePath, "play");
                System.IO.Directory.CreateDirectory(dir);
                string outPath = System.IO.Path.Combine(dir,
                    Math.Abs(uri.GetHashCode()).ToString("X8") + ".mp4");
                if (System.IO.File.Exists(outPath) && new System.IO.FileInfo(outPath).Length > 0) return outPath;

                string res = _helper.CallStatic<string>("copyToCache", _activity, uri, outPath);
                return res == "ok" ? outPath : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] copyToCache failed: {e.Message}");
                return null;
            }
        }
    }
}
