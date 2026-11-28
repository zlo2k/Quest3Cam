using System.IO;
using UnityEditor;
using UnityEngine;

namespace QuestCam.Editor
{
    /// <summary>Editor-side checks for the pure-C# MP4 helpers (no device needed).</summary>
    public static class QuestCamTools
    {
        [MenuItem("QuestCam/Tools/Verify st3d patch", priority = 40)]
        public static void VerifySt3dPatch()
        {
            string source = System.Environment.GetEnvironmentVariable("QC_MP4_IN");
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
            {
                Debug.LogError($"[QuestCam] QC_MP4_IN not set or missing: {source}");
                return;
            }

            string work = Path.Combine(Path.GetTempPath(), "qc_st3d_test.mp4");
            File.Copy(source, work, true);
            long before = new FileInfo(work).Length;
            bool ok = Mp4StereoMetadata.Apply(work, StereoLayout.SideBySide);
            long after = new FileInfo(work).Length;
            Debug.Log($"[QuestCam] st3d patch applied={ok} before={before} after={after} delta={after - before} file={work}");

            // Second run must be a no-op (st3d already present).
            bool again = Mp4StereoMetadata.Apply(work, StereoLayout.SideBySide);
            Debug.Log($"[QuestCam] st3d patch second run={again} size={new FileInfo(work).Length}");
        }

        [MenuItem("QuestCam/Tools/Verify OU patch", priority = 41)]
        public static void VerifyOuPatch()
        {
            string source = System.Environment.GetEnvironmentVariable("QC_MP4_IN");
            if (string.IsNullOrEmpty(source) || !File.Exists(source)) return;
            string work = Path.Combine(Path.GetTempPath(), "qc_st3d_ou.mp4");
            File.Copy(source, work, true);
            bool ok = Mp4StereoMetadata.Apply(work, StereoLayout.TopBottom);
            Debug.Log($"[QuestCam] OU patch applied={ok} size={new FileInfo(work).Length} file={work}");
        }
    }
}
