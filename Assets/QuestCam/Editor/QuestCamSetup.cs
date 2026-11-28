using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using Meta.XR;

namespace QuestCam.Editor
{
    /// <summary>One-shot project configuration, usable from the menu or from batch mode.</summary>
    public static class QuestCamSetup
    {
        public const string PackageName = "com.questcam.app";
        public const string ScenePath = "Assets/QuestCam/Scenes/Main.unity";

        [MenuItem("QuestCam/Configure Project", priority = 1)]
        public static void Configure()
        {
            ConfigurePlayerSettings();
            ConfigureXr();
            ConfigureOpenXrFeatures();
            ConfigureOvrProjectConfig();
            CreateScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[QuestCam] Project configured");
        }

        [MenuItem("QuestCam/2. Build APK", priority = 2)]
        public static void BuildMenu() => QuestCamBuild.BuildApk();

        private static void ConfigurePlayerSettings()
        {
            PlayerSettings.companyName = "QuestCam";
            PlayerSettings.productName = "QuestCam";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, PackageName);
            PlayerSettings.bundleVersion = "0.1.0";
            PlayerSettings.Android.bundleVersionCode = 1;

            // Meta's OpenXR plugin requires linear lighting; the capture shaders convert to
            // display-referred sRGB explicitly before encoding.
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)32;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)34;
            PlayerSettings.Android.useCustomKeystore = false;
            PlayerSettings.Android.forceInternetPermission = false;
            PlayerSettings.Android.forceSDCardPermission = false;

            // Vulkan first (Meta's recommended API on Quest 3; several Meta XR OpenXR features
            // are Vulkan-only), GLES3 kept as a fallback.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
            {
                UnityEngine.Rendering.GraphicsDeviceType.Vulkan,
                UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3,
            });

            PlayerSettings.SetApiCompatibilityLevel(NamedBuildTarget.Android, ApiCompatibilityLevel.NET_Standard);
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            EditorUserBuildSettings.buildAppBundle = false;
            EditorUserBuildSettings.androidBuildSystem = AndroidBuildSystem.Gradle;
            PlayerSettings.gcIncremental = true;
            PlayerSettings.allowUnsafeCode = true;

            Debug.Log("[QuestCam] PlayerSettings configured (Android, ARM64, IL2CPP, GLES3, Gamma, minSdk 32, targetSdk 34)");
        }

        private static XRGeneralSettingsPerBuildTarget GetOrCreatePerBuildTarget()
        {
            var type = typeof(XRGeneralSettingsPerBuildTarget);
            var method = type.GetMethod("GetOrCreate", BindingFlags.NonPublic | BindingFlags.Static);
            if (method != null)
            {
                return method.Invoke(null, null) as XRGeneralSettingsPerBuildTarget;
            }
            throw new Exception("XRGeneralSettingsPerBuildTarget.GetOrCreate() not found");
        }

        private static void ConfigureXr()
        {
            var perTarget = GetOrCreatePerBuildTarget();
            if (perTarget == null)
            {
                Debug.LogError("[QuestCam] Cannot create XR settings container");
                return;
            }

            const BuildTargetGroup group = BuildTargetGroup.Android;
            if (!perTarget.HasManagerSettingsForBuildTarget(group))
            {
                perTarget.CreateDefaultManagerSettingsForBuildTarget(group);
            }

            var manager = perTarget.ManagerSettingsForBuildTarget(group);
            if (manager == null)
            {
                Debug.LogError("[QuestCam] No XR manager settings for Android");
                return;
            }

            bool assigned = XRPackageMetadataStore.AssignLoader(manager, "UnityEngine.XR.OpenXR.OpenXRLoader", group);
            var general = perTarget.SettingsForBuildTarget(group);
            if (general != null)
            {
                general.InitManagerOnStart = true;
                EditorUtility.SetDirty(general);
            }
            EditorUtility.SetDirty(perTarget);
            Debug.Log($"[QuestCam] OpenXR loader assigned for Android: {assigned}");
        }

        private static void ConfigureOpenXrFeatures()
        {
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null)
            {
                Debug.LogError("[QuestCam] OpenXR settings for Android not found");
                return;
            }

            int enabledCount = 0;
            int total = 0;
            // Controller interaction profiles are required by OpenXR validation, plus every
            // Meta XR feature (passthrough, hands, foveation, spatial entities, ...).
            var extraProfiles = new HashSet<string>
            {
                "OculusTouchControllerProfile",
                "MetaQuestTouchPlusControllerProfile",
                "MetaQuestTouchProControllerProfile",
            };

            // OpenXR features live as sub-assets of the per-build-target OpenXRSettings asset.
            string assetPath = AssetDatabase.GetAssetPath(settings);
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (asset is not OpenXRFeature feature) continue;
                total++;
                string ns = feature.GetType().Namespace ?? string.Empty;
                string typeName = feature.GetType().Name;
                bool wanted = ns.StartsWith("Meta.XR", StringComparison.Ordinal) ||
                              ns.StartsWith("UnityEngine.XR.OpenXR.Features.MetaQuestSupport", StringComparison.Ordinal) ||
                              extraProfiles.Contains(typeName);

                if (!wanted) continue;
                if (!feature.enabled)
                {
                    feature.enabled = true;
                    EditorUtility.SetDirty(feature);
                }
                enabledCount++;
            }

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Debug.Log($"[QuestCam] Enabled {enabledCount} Meta OpenXR features for Android (total features: {total})");
        }

        private static void ConfigureOvrProjectConfig()
        {
            var config = OVRProjectConfig.CachedProjectConfig;
            if (config == null)
            {
                Debug.LogError("[QuestCam] OVRProjectConfig missing");
                return;
            }

            config.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Supported;
            config.isPassthroughCameraAccessEnabled = true;
            config.targetDeviceTypes = new System.Collections.Generic.List<OVRProjectConfig.DeviceType>
            {
                OVRProjectConfig.DeviceType.Quest3,
                OVRProjectConfig.DeviceType.Quest3S,
            };
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
            Debug.Log($"[QuestCam] OVRProjectConfig: passthrough={config.insightPassthroughSupport}, PCA={config.isPassthroughCameraAccessEnabled}");
        }

        private static void CreateScene()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath) ?? "Assets/QuestCam/Scenes");
            if (File.Exists(ScenePath))
            {
                Debug.Log("[QuestCam] Scene already exists");
            }
            else
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var go = new GameObject("App");
                go.AddComponent<AppBootstrap>();
                EditorSceneManager.SaveScene(scene, ScenePath);
            }

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, string.Empty);
            AssetDatabase.Refresh();
        }

        [MenuItem("QuestCam/Log Configuration", priority = 20)]
        public static void LogConfiguration()
        {
            Debug.Log($"[QuestCam] package={PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android)} " +
                      $"backend={PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android)} " +
                      $"arch={PlayerSettings.Android.targetArchitectures} " +
                      $"minSdk={PlayerSettings.Android.minSdkVersion} " +
                      $"targetSdk={PlayerSettings.Android.targetSdkVersion} " +
                      $"colorSpace={PlayerSettings.colorSpace}");
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings != null)
            {
                var names = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(settings))
                    .OfType<OpenXRFeature>()
                    .Where(f => f.enabled)
                    .Select(f => f.GetType().Name).ToArray();
                Debug.Log($"[QuestCam] enabled features: {string.Join(", ", names)}");
            }
        }

        [MenuItem("QuestCam/Log OpenXR Validation", priority = 21)]
        public static void LogOpenXrValidation()
        {
            var issues = new System.Collections.Generic.List<OpenXRFeature.ValidationRule>();
            OpenXRProjectValidation.GetCurrentValidationIssues(issues, BuildTargetGroup.Android);
            Debug.Log($"[QuestCam] OpenXR validation issues: {issues.Count}");
            foreach (var issue in issues)
            {
                string level = issue.error ? "ERROR" : "WARN";
                Debug.Log($"[QuestCam] VALIDATION {level}: {issue.message} (autoFix={issue.fixItAutomatic})");
            }
        }
    }
}
