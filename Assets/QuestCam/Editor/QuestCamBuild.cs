using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace QuestCam.Editor
{
    public static class QuestCamBuild
    {
        public const string OutputApk = "Builds/QuestCam.apk";

        [MenuItem("QuestCam/3. Build APK (batch)", priority = 3)]
        public static void BuildApk()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OutputApk) ?? "Builds");

            var scenes = new[] { QuestCamSetup.ScenePath };
            if (!File.Exists(QuestCamSetup.ScenePath))
            {
                Debug.LogError($"[QuestCam] Scene missing: {QuestCamSetup.ScenePath}");
                EditorApplication.Exit(2);
                return;
            }

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = OutputApk,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None,
            };

            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            Debug.Log($"[QuestCam] BUILD result={summary.result} size={summary.totalSize} " +
                      $"errors={summary.totalErrors} warnings={summary.totalWarnings} " +
                      $"time={summary.totalTime} output={summary.outputPath}");

            if (summary.result != BuildResult.Succeeded)
            {
                foreach (var step in report.steps)
                {
                    foreach (var msg in step.messages)
                    {
                        if (msg.type == LogType.Error || msg.type == LogType.Exception)
                            Debug.LogError($"[QuestCam] build step {step.name}: {msg.content}");
                    }
                }
                EditorApplication.Exit(3);
            }
            else
            {
                EditorApplication.Exit(0);
            }
        }
    }
}
