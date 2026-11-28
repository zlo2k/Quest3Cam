using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace QuestCam
{
    /// <summary>Captures stills from the composed stereo frame and saves them via MediaStore.</summary>
    public class PhotoCapture : MonoBehaviour
    {
        public bool IsBusy { get; private set; }

        /// <summary>Grabs the current composed frame and stores it.</summary>
        public void Capture(FrameComposer composer, AppSettings settings, CameraSystem cameras,
            Action<string> onSaved, Action<string> onError)
        {
            if (IsBusy)
            {
                onError?.Invoke("Сохранение уже идёт.");
                return;
            }
            if (composer == null || composer.Composite == null)
            {
                onError?.Invoke("Нет изображения с камеры.");
                return;
            }
            StartCoroutine(CaptureRoutine(composer, settings, cameras, onSaved, onError));
        }

        private IEnumerator CaptureRoutine(FrameComposer composer, AppSettings settings, CameraSystem cameras,
            Action<string> onSaved, Action<string> onError)
        {
            IsBusy = true;
            string error = null;
            string saved = null;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

            Texture2D mainTex = null;
            yield return Readback(composer.Composite,
                tex => mainTex = tex,
                e => error = e);

            if (mainTex == null && error == null) error = "Не удалось прочитать кадр.";

            if (mainTex != null)
            {
                var jpeg = mainTex.EncodeToJPG(settings.jpegQuality);
                string layoutTag = settings.layout.ShortLabel();
                string name = $"QuestCam_{stamp}_{layoutTag}_{mainTex.width}x{mainTex.height}.jpg";
                saved = MediaStoreBridge.PublishImage(jpeg, name);
                if (string.IsNullOrEmpty(saved)) error = "Не удалось сохранить фото.";
                Destroy(mainTex);
            }

            if (error == null && settings.saveSeparateEyes && settings.layout.IsStereo() &&
                cameras != null && cameras.IsReady)
            {
                yield return CaptureEye(cameras, settings, 0, stamp);
                yield return CaptureEye(cameras, settings, 1, stamp);
            }

            IsBusy = false;
            if (error != null) onError?.Invoke(error);
            else onSaved?.Invoke(saved);
        }

        private IEnumerator CaptureEye(CameraSystem cameras, AppSettings settings, int eye, string stamp)
        {
            var eyeRes = cameras.EyeResolution;
            var rt = RenderTexture.GetTemporary(eyeRes.x, eyeRes.y, 0, RenderTextureFormat.ARGB32);
            var shader = Shader.Find("QuestCam/Composite");
            var mat = shader != null ? new Material(shader) : null;
            if (mat != null)
            {
                mat.SetTexture("_LeftTex", cameras.LeftTexture);
                mat.SetTexture("_RightTex", cameras.RightTexture);
                mat.SetFloat("_Layout", 0f);
                mat.SetFloat("_MonoEye", eye);
                mat.SetFloat("_FlipY", settings.flipSourceY ? 1f : 0f);
                mat.SetFloat("_FlipX", settings.flipSourceX ? 1f : 0f);
                Graphics.Blit(Texture2D.whiteTexture, rt, mat);
                Destroy(mat);
            }

            Texture2D tex = null;
            yield return Readback(rt, t => tex = t, _ => { });
            RenderTexture.ReleaseTemporary(rt);

            if (tex != null)
            {
                var jpeg = tex.EncodeToJPG(settings.jpegQuality);
                string suffix = eye == 0 ? "L" : "R";
                MediaStoreBridge.PublishImage(jpeg, $"QuestCam_{stamp}_{suffix}_{tex.width}x{tex.height}.jpg");
                Destroy(tex);
            }
        }

        private static IEnumerator Readback(RenderTexture source, Action<Texture2D> onDone, Action<string> onError)
        {
            var request = AsyncGPUReadback.Request(source, 0, TextureFormat.RGBA32);
            while (!request.done) yield return null;

            if (request.hasError)
            {
                onError?.Invoke("Ошибка чтения кадра с GPU.");
                yield break;
            }

            var data = request.GetData<byte>();
            var tex = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            tex.LoadRawTextureData(data);
            tex.Apply(false);
            onDone?.Invoke(tex);
        }
    }
}
