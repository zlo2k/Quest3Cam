using UnityEngine;
using UnityEngine.Rendering;

namespace QuestCam
{
    /// <summary>
    /// Packs the two eye streams into a single frame (mono / side-by-side / over-under)
    /// inside a render texture. This texture is the one previewed AND recorded, so what
    /// you see in the viewfinder is exactly what lands in the file.
    /// </summary>
    public class FrameComposer : MonoBehaviour
    {
        public RenderTexture Composite { get; private set; }
        public Vector2Int FrameSize { get; private set; }
        public StereoLayout Layout { get; private set; } = StereoLayout.SideBySide;

        private Material _material;
        private static readonly int LeftTexId = Shader.PropertyToID("_LeftTex");
        private static readonly int RightTexId = Shader.PropertyToID("_RightTex");
        private static readonly int LayoutId = Shader.PropertyToID("_Layout");
        private static readonly int MonoEyeId = Shader.PropertyToID("_MonoEye");
        private static readonly int FlipYId = Shader.PropertyToID("_FlipY");
        private static readonly int FlipXId = Shader.PropertyToID("_FlipX");
        private static readonly int SwapEyesId = Shader.PropertyToID("_SwapEyes");

        public AppSettings Settings { get; set; }

        private bool EnsureTarget(Vector2Int frameSize)
        {
            if (Composite != null && Composite.IsCreated() && FrameSize == frameSize) return true;
            Release();
            FrameSize = frameSize;
            var desc = new RenderTextureDescriptor(frameSize.x, frameSize.y, RenderTextureFormat.ARGB32, 0)
            {
                sRGB = false,
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
            };
            Composite = new RenderTexture(desc) { name = "QuestCam_Composite", filterMode = FilterMode.Bilinear };
            if (!Composite.Create())
            {
                Debug.LogError($"[QuestCam] Cannot create composite RT {frameSize.x}x{frameSize.y}");
                return false;
            }
            return true;
        }

        private bool EnsureMaterial()
        {
            if (_material != null) return true;
            var shader = Shader.Find("QuestCam/Composite");
            if (shader == null)
            {
                Debug.LogError("[QuestCam] Shader QuestCam/Composite not found.");
                return false;
            }
            _material = new Material(shader) { hideFlags = HideFlags.DontSave };
            return true;
        }

        /// <summary>Composites the current camera textures. Returns false if the frame is not ready.</summary>
        public bool Compose(Texture left, Texture right, Vector2Int eyeResolution, StereoLayout layout,
            int monoEye, bool flipY, bool flipX, bool swapEyes)
        {
            if (!layout.IsStereo())
            {
                var source = monoEye == 0 ? left : right;
                left = right = source;
            }
            if (left == null || right == null) return false;
            if (!EnsureMaterial()) return false;

            var frameSize = layout.FrameSize(eyeResolution);
            if (!EnsureTarget(frameSize)) return false;

            Layout = layout;
            _material.SetTexture(LeftTexId, left);
            _material.SetTexture(RightTexId, right);
            _material.SetFloat(LayoutId, (float)(int)layout);
            _material.SetFloat(MonoEyeId, monoEye);
            _material.SetFloat(FlipYId, flipY ? 1f : 0f);
            _material.SetFloat(FlipXId, flipX ? 1f : 0f);
            _material.SetFloat(SwapEyesId, swapEyes ? 1f : 0f);

            Graphics.Blit(Texture2D.whiteTexture, Composite, _material, 0);
            return true;
        }

        public void Release()
        {
            if (Composite != null)
            {
                Composite.Release();
                Destroy(Composite);
                Composite = null;
            }
        }

        private void OnDestroy()
        {
            Release();
            if (_material != null)
            {
                Destroy(_material);
                _material = null;
            }
        }
    }
}
