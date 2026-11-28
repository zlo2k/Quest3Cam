using System;
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using UnityEngine;
using UnityEngine.Android;

namespace QuestCam
{
    /// <summary>
    /// Owns the two Passthrough Camera API streams (left and right RGB cameras) and
    /// exposes them as GPU textures. Handles the runtime permission request and
    /// rebuilding the streams when the requested resolution changes.
    /// </summary>
    public class CameraSystem : MonoBehaviour
    {
        public const string CameraPermission = OVRPermissionsRequester.PassthroughCameraAccessPermission;
        public const string MicrophonePermission = "android.permission.RECORD_AUDIO";

        public enum State { Idle, WaitingForPermission, Starting, Ready, Failed }

        public State Current { get; private set; } = State.Idle;
        public string LastError { get; private set; } = string.Empty;

        public Texture LeftTexture { get; private set; }
        public Texture RightTexture { get; private set; }
        public PassthroughCameraAccess Left { get; private set; }
        public PassthroughCameraAccess Right { get; private set; }

        public Vector2Int EyeResolution { get; private set; }
        public int RequestedFps { get; private set; }
        public bool IsReady => Current == State.Ready && LeftTexture != null && RightTexture != null;

        public event Action Ready;
        public event Action<string> Failed;

        private GameObject _leftGo;
        private GameObject _rightGo;
        private bool _supported;

        public static bool PermissionGranted => Permission.HasUserAuthorizedPermission(CameraPermission);

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
        }

        public void Initialize(Vector2Int requestedEye, int fps)
        {
            StopAllCoroutines();
            RequestedFps = Mathf.Clamp(fps, 15, 60);
            StartCoroutine(StartRoutine(requestedEye));
        }

        private IEnumerator StartRoutine(Vector2Int requestedEye)
        {
            Current = State.WaitingForPermission;
            LastError = string.Empty;

            _supported = PassthroughCameraAccess.IsSupported;
            if (!_supported)
            {
                Fail("Устройство не поддерживает Passthrough Camera API (нужна Quest 3/3S и Horizon OS 74+).");
                yield break;
            }

            if (!Permission.HasUserAuthorizedPermission(CameraPermission))
            {
                Debug.Log($"[QuestCam] Requesting {CameraPermission}");
                Permission.RequestUserPermission(CameraPermission);
                // The PCA component itself waits for the permission, but we poll here so the
                // UI can show a clear state instead of a silent black preview.
                float deadline = Time.realtimeSinceStartup + 120f;
                while (!Permission.HasUserAuthorizedPermission(CameraPermission) &&
                       Time.realtimeSinceStartup < deadline)
                {
                    yield return new WaitForSeconds(0.25f);
                }

                if (!Permission.HasUserAuthorizedPermission(CameraPermission))
                {
                    Fail("Разрешение на камеру не выдано.\nРазрешите доступ к камере в настройках приложения.");
                    yield break;
                }
            }

            yield return null;
            CreateStreams(requestedEye, RequestedFps);

            // Wait until both cameras deliver at least one frame.
            Current = State.Starting;
            float startDeadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < startDeadline)
            {
                if (Left != null && Right != null && Left.IsPlaying && Right.IsPlaying)
                {
                    break;
                }
                yield return null;
            }

            if (Left == null || Right == null || !Left.IsPlaying || !Right.IsPlaying)
            {
                Fail("Камера не запустилась. Проверьте, что passthrough включён и приложение имеет доступ к камере.");
                yield break;
            }

            LeftTexture = Left.GetTexture();
            RightTexture = Right.GetTexture();
            EyeResolution = Left.CurrentResolution;

            if (Right.CurrentResolution != Left.CurrentResolution)
            {
                Debug.LogWarning($"[QuestCam] Camera resolutions differ: L={Left.CurrentResolution} R={Right.CurrentResolution}");
            }

            Current = State.Ready;
            Debug.Log($"[QuestCam] Cameras ready at {EyeResolution.x}x{EyeResolution.y} @ {RequestedFps}fps");
            Ready?.Invoke();
        }

        private void CreateStreams(Vector2Int requestedEye, int fps)
        {
            DestroyStreams();

            _leftGo = CreateCamera("QuestCam_PCA_Left", PassthroughCameraAccess.CameraPositionType.Left,
                requestedEye, fps);
            _rightGo = CreateCamera("QuestCam_PCA_Right", PassthroughCameraAccess.CameraPositionType.Right,
                requestedEye, fps);

            Left = _leftGo.GetComponent<PassthroughCameraAccess>();
            Right = _rightGo.GetComponent<PassthroughCameraAccess>();
        }

        private GameObject CreateCamera(string name, PassthroughCameraAccess.CameraPositionType pos,
            Vector2Int requestedEye, int fps)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            // Keep it inactive until configured: MaxFramerate can only be set while disabled.
            go.SetActive(false);
            var pca = go.AddComponent<PassthroughCameraAccess>();
            pca.CameraPosition = pos;
            pca.RequestedResolution = requestedEye;
            pca.MaxFramerate = fps;
            go.SetActive(true);
            return go;
        }

        public void Rebuild(Vector2Int requestedEye, int fps)
        {
            Initialize(requestedEye, fps);
        }

        private void DestroyStreams()
        {
            LeftTexture = null;
            RightTexture = null;
            if (_leftGo != null) Destroy(_leftGo);
            if (_rightGo != null) Destroy(_rightGo);
            _leftGo = null;
            _rightGo = null;
            Left = null;
            Right = null;
        }

        /// <summary>Supported resolutions of the left camera (requires the camera permission).</summary>
        public List<Vector2Int> GetSupportedResolutions()
        {
            var list = new List<Vector2Int>();
            if (!Permission.HasUserAuthorizedPermission(CameraPermission)) return list;
            var raw = PassthroughCameraAccess.GetSupportedResolutions(PassthroughCameraAccess.CameraPositionType.Left);
            if (raw != null) list.AddRange(raw);
            list.Sort((a, b) => (a.x * a.y).CompareTo(b.x * b.y));
            return list;
        }

        private void Fail(string message)
        {
            Current = State.Failed;
            LastError = message;
            Debug.LogError($"[QuestCam] {message}");
            Failed?.Invoke(message);
        }

        public void Shutdown()
        {
            StopAllCoroutines();
            DestroyStreams();
            Current = State.Idle;
        }

        private void OnDestroy() => DestroyStreams();
    }
}
