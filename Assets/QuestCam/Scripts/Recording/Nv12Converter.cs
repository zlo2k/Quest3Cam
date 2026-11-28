using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace QuestCam
{
    /// <summary>
    /// GPU-side RGBA -> NV12 conversion. Produces one R8 texture whose rows are
    /// [Y plane][CbCr plane], so a single AsyncGPUReadback yields an encoder-ready buffer.
    /// </summary>
    public class Nv12Converter : IDisposable
    {
        private ComputeShader _shader;
        private int _kernel = -1;
        private RenderTexture _output;
        private Vector2Int _size;

        private static readonly int SourceId = Shader.PropertyToID("_Source");
        private static readonly int OutId = Shader.PropertyToID("_Out");
        private static readonly int WidthId = Shader.PropertyToID("_Width");
        private static readonly int HeightId = Shader.PropertyToID("_Height");
        private static readonly int FlipYId = Shader.PropertyToID("_FlipY");

        public RenderTexture Output => _output;
        public Vector2Int Size => _size;
        public bool IsReady => _output != null && _shader != null;

        public Nv12Converter()
        {
            _shader = Resources.Load<ComputeShader>("QuestCam/Nv12Convert");
            if (_shader == null)
            {
                var all = Resources.FindObjectsOfTypeAll<ComputeShader>();
                foreach (var cs in all)
                {
                    if (cs.name == "Nv12Convert") { _shader = cs; break; }
                }
            }
            if (_shader == null)
            {
                Debug.LogError("[QuestCam] Nv12Convert compute shader not found.");
                return;
            }
            _kernel = _shader.FindKernel("CSMain");
        }

        public bool Ensure(Vector2Int size)
        {
            if (_shader == null || _kernel < 0) return false;
            if (size.x <= 0 || size.y <= 0) return false;
            if (_output != null && _size == size) return true;

            Release();
            _size = size;
            var desc = new RenderTextureDescriptor(size.x, size.y + size.y / 2, RenderTextureFormat.R8, 0)
            {
                sRGB = false,
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
                enableRandomWrite = true,
            };
            _output = new RenderTexture(desc) { name = "QuestCam_NV12", filterMode = FilterMode.Point };
            if (!_output.Create())
            {
                Debug.LogError($"[QuestCam] Cannot create NV12 RT {size.x}x{size.y}");
                return false;
            }
            return true;
        }

        /// <summary>Converts <paramref name="source"/> into the internal NV12 texture. Call before readback.</summary>
        public void Convert(RenderTexture source, bool flipY)
        {
            if (!IsReady || !Ensure(_size)) return;
            if (source == null) return;

            int totalHeight = _size.y + _size.y / 2;
            _shader.SetTexture(_kernel, SourceId, source);
            _shader.SetTexture(_kernel, OutId, _output);
            _shader.SetInt(WidthId, _size.x);
            _shader.SetInt(HeightId, _size.y);
            _shader.SetFloat(FlipYId, flipY ? 1f : 0f);
            _shader.Dispatch(_kernel, Mathf.CeilToInt(_size.x / 8f), Mathf.CeilToInt(totalHeight / 8f), 1);
        }

        public byte[] Readback()
        {
            if (_output == null) return null;
            var request = AsyncGPUReadback.Request(_output, 0, TextureFormat.R8);
            request.WaitForCompletion();
            if (request.hasError) return null;
            var data = request.GetData<byte>();
            var bytes = new byte[data.Length];
            data.CopyTo(bytes);
            return bytes;
        }

        public void Release()
        {
            if (_output != null)
            {
                _output.Release();
                UnityEngine.Object.Destroy(_output);
                _output = null;
            }
        }

        public void Dispose() => Release();
    }
}
