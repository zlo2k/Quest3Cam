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

        public static readonly Vector2Int HighResolution = new(1728, 1728);
        public Vector2Int EyeResolution { get; private set; }
        public int RequestedFps { get; private set; }
        public bool IsReady => Current == State.Ready && (!_useLeft || LeftTexture != null) && (!_useRight || RightTexture != null);

        public event Action Ready;
        public event Action<string> Failed;

        private bool _useLeft = true;
        private bool _useRight = true;
        private GameObject _leftGo;
        private GameObject _rightGo;
        private bool _supported;

        public static bool PermissionGranted => Permission.HasUserAuthorizedPermission(CameraPermission);

        public void Configure(AppSettings settings)
        {
            StopAllCoroutines();
            DestroyStreams();
            _useLeft = settings.layout.IsStereo() || settings.monoEye == 0;
            _useRight = settings.layout.IsStereo() || settings.monoEye == 1;
            RequestedFps = settings.captureFps;
            StartCoroutine(StartRoutine(new Vector2Int(settings.eyeWidth, settings.eyeHeight), !settings.manualResolution));
        }

        private IEnumerator StartRoutine(Vector2Int requestedEye, bool automatic)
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
            var sizes = GetSupportedResolutions();
            if (automatic)
            {
                requestedEye = sizes.Count > 0 ? sizes[sizes.Count - 1] : HighResolution;
                for (int i = sizes.Count - 1; i >= 0; i--)
                {
                    if (sizes[i].x != sizes[i].y) continue;
                    requestedEye = sizes[i];
                    break;
                }
            }

            bool probeHighResolution = !automatic && requestedEye == HighResolution && !sizes.Contains(requestedEye);
            Current = State.Starting;
            var fallback = new Vector2Int(1280, 1280);
            while (true)
            {
                Debug.Log($"[QuestCam] Opening L={_useLeft} R={_useRight} requested={requestedEye} fps={RequestedFps}");
                if (_useLeft)
                {
                    _leftGo = CreateCamera("QuestCam_PCA_Left", PassthroughCameraAccess.CameraPositionType.Left, requestedEye, RequestedFps);
                    Left = _leftGo.GetComponent<PassthroughCameraAccess>();
                }
                if (_useRight)
                {
                    _rightGo = CreateCamera("QuestCam_PCA_Right", PassthroughCameraAccess.CameraPositionType.Right, requestedEye, RequestedFps);
                    Right = _rightGo.GetComponent<PassthroughCameraAccess>();
                }

                float deadline = Time.realtimeSinceStartup + 12f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    if (Left != null && Left.IsPlaying) LeftTexture = Left.GetTexture();
                    if (Right != null && Right.IsPlaying) RightTexture = Right.GetTexture();
                    if ((!_useLeft || LeftTexture != null) && (!_useRight || RightTexture != null)) break;
                    yield return null;
                }
                bool matching = Left == null || Right == null || Left.CurrentResolution == Right.CurrentResolution;
                if ((!_useLeft || LeftTexture != null) && (!_useRight || RightTexture != null) && matching)
                {
                    EyeResolution = (Left != null ? Left : Right).CurrentResolution;
                    if (EyeResolution.x > 0 && EyeResolution.y > 0) break;
                }
                DestroyStreams();
                if ((!automatic && !probeHighResolution) || requestedEye.x <= fallback.x || !sizes.Contains(fallback))
                {
                    Fail("Не удалось открыть выбранный режим камеры. Попробуйте другой размер или 30 fps.");
                    yield break;
                }
                requestedEye = fallback;
                yield return null;
            }

            Current = State.Ready;
            Debug.Log($"[QuestCam] Cameras ready at {EyeResolution.x}x{EyeResolution.y} @ {RequestedFps}fps");
            Ready?.Invoke();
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

        private void DestroyStreams()
        {
            EyeResolution = Vector2Int.zero;
            LeftTexture = null;
            RightTexture = null;
            if (_leftGo != null)
            {
                _leftGo.SetActive(false);
                Destroy(_leftGo);
            }
            if (_rightGo != null)
            {
                _rightGo.SetActive(false);
                Destroy(_rightGo);
            }
            _leftGo = null;
            _rightGo = null;
            Left = null;
            Right = null;
        }

        /// <summary>Supported resolutions shared by the active cameras (requires the camera permission).</summary>
        public List<Vector2Int> GetSupportedResolutions()
        {
            var list = new List<Vector2Int>();
            if (!Permission.HasUserAuthorizedPermission(CameraPermission)) return list;
            var raw = PassthroughCameraAccess.GetSupportedResolutions(_useLeft
                ? PassthroughCameraAccess.CameraPositionType.Left : PassthroughCameraAccess.CameraPositionType.Right);
            if (raw != null) list.AddRange(raw);
            if (_useLeft && _useRight)
            {
                var right = PassthroughCameraAccess.GetSupportedResolutions(PassthroughCameraAccess.CameraPositionType.Right);
                var common = right == null ? new HashSet<Vector2Int>() : new HashSet<Vector2Int>(right);
                list.RemoveAll(size => !common.Contains(size));
            }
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
