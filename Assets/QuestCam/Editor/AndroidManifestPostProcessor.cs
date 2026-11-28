#if UNITY_ANDROID
using System.IO;
using System.Text;
using UnityEditor.Android;
using UnityEngine;

namespace QuestCam.Editor
{
    /// <summary>
    /// Unity has no UI-free way to add Android permissions when Meta regenerates the manifest,
    /// so patch the generated Gradle manifest right before it is compiled. This keeps the
    /// Passthrough Camera API permission in place without hand-editing generated files.
    /// </summary>
    public class AndroidManifestPostProcessor : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 1000;

        private static readonly string[] RequiredPermissions =
        {
            "horizonos.permission.HEADSET_CAMERA",
            "android.permission.RECORD_AUDIO",
        };

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
            {
                Debug.LogWarning($"[QuestCam] Manifest not found at {manifestPath}");
                return;
            }

            string manifest = File.ReadAllText(manifestPath);
            var sb = new StringBuilder(manifest);
            bool changed = false;

            foreach (var permission in RequiredPermissions)
            {
                if (manifest.Contains(permission)) continue;
                string line = $"    <uses-permission android:name=\"{permission}\" />\n";
                int index = sb.ToString().IndexOf("</manifest>", System.StringComparison.Ordinal);
                if (index < 0) continue;
                sb.Insert(index, line);
                changed = true;
                Debug.Log($"[QuestCam] Added permission {permission}");
            }

            if (changed)
            {
                File.WriteAllText(manifestPath, sb.ToString());
                Debug.Log("[QuestCam] AndroidManifest.xml patched");
            }
        }
    }
}
#endif
