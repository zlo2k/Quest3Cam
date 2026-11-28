using System;
using UnityEngine;

namespace QuestCam
{
    /// <summary>C# side of com.questcam.Mp4Recorder (Java). Encodes NV12 frames + mic audio to MP4.</summary>
    public class Mp4RecorderBridge : IDisposable
    {
        private AndroidJavaObject _recorder;
        private bool _unavailable;
        private AndroidJavaObject _directBuffer;
        private IntPtr _directPtr = IntPtr.Zero;
        private int _directCapacity;

        public bool IsAvailable => !_unavailable;
        public bool IsRunning => _recorder != null && _recorder.Call<bool>("isRunning");

        public string EncoderName
        {
            get
            {
                if (_recorder == null) return "n/a";
                try { return _recorder.Call<string>("getEncoderName") ?? "n/a"; }
                catch { return "n/a"; }
            }
        }

        private bool Ensure()
        {
            if (_recorder != null) return true;
            if (_unavailable) return false;
            if (Application.platform != RuntimePlatform.Android)
            {
                _unavailable = true;
                return false;
            }
            try
            {
                _recorder = new AndroidJavaObject("com.questcam.Mp4Recorder");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] Mp4Recorder (Java) unavailable: {e.Message}");
                _unavailable = true;
                return false;
            }
        }

        /// <summary>Returns null on success, otherwise an error message.</summary>
        public string Start(string outputPath, int width, int height, int fps, int bitrateBps,
            string codec, bool withAudio, int sampleRate, int channels)
        {
            if (!Ensure()) return "Java recorder unavailable";
            try
            {
                string result = _recorder.Call<string>("start", outputPath, width, height, fps, bitrateBps,
                    codec, withAudio, sampleRate, channels);
                if (string.IsNullOrEmpty(result))
                {
                    AcquireDirectBuffer();
                }
                return result;
            }
            catch (Exception e)
            {
                return $"start failed: {e.Message}";
            }
        }

        /// <summary>
        /// Grabs the Java-side direct ByteBuffer once. Writing frames into it and calling
        /// pushVideoDirect avoids marshalling a multi-megabyte array through JNI on every frame
        /// (that cost ~160 ms per frame and dropped the whole app to ~6 fps).
        /// </summary>
        private void AcquireDirectBuffer()
        {
            try
            {
                _directBuffer = _recorder.Call<AndroidJavaObject>("getDirectBuffer");
                if (_directBuffer == null)
                {
                    Debug.LogWarning("[QuestCam] getDirectBuffer returned null; falling back to byte[] pushes");
                    return;
                }
                _directCapacity = _directBuffer.Call<int>("capacity");
                unsafe
                {
                    _directPtr = (IntPtr)AndroidJNI.GetDirectBufferAddress(_directBuffer.GetRawObject());
                }
                if (_directPtr == IntPtr.Zero)
                {
                    Debug.LogWarning("[QuestCam] direct buffer address unavailable; falling back to byte[] pushes");
                }
                else
                {
                    Debug.Log($"[QuestCam] direct frame buffer ready: {_directCapacity} bytes");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCam] direct buffer setup failed: {e.Message}");
                _directPtr = IntPtr.Zero;
            }
        }

        public bool HasDirectBuffer => _directPtr != IntPtr.Zero && _directCapacity > 0;

        /// <summary>Copies the frame into the shared direct buffer and encodes it (no JNI array).</summary>
        public void PushDirect(byte[] nv12, long ptsUs, bool requestKeyFrame)
        {
            if (!HasDirectBuffer)
            {
                Push(nv12, ptsUs, requestKeyFrame);
                return;
            }
            try
            {
                int length = Mathf.Min(nv12.Length, _directCapacity);
                System.Runtime.InteropServices.Marshal.Copy(nv12, 0, _directPtr, length);
                _recorder.Call("pushVideoDirect", ptsUs, requestKeyFrame);
            }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] pushVideoDirect failed: {e.Message}");
            }
        }

        public void Push(byte[] nv12, long ptsUs, bool requestKeyFrame)
        {
            if (_recorder == null || nv12 == null) return;
            try
            {
                _recorder.Call("pushVideo", nv12, ptsUs, requestKeyFrame);
            }
            catch (Exception e)
            {
                Debug.LogError($"[QuestCam] pushVideo failed: {e.Message}");
            }
        }

        /// <summary>Returns null on success, otherwise an error message.</summary>
        public string Finish()
        {
            if (_recorder == null) return "recorder not started";
            try
            {
                return _recorder.Call<string>("finish");
            }
            catch (Exception e)
            {
                return $"finish failed: {e.Message}";
            }
        }

        public void Cancel()
        {
            if (_recorder == null) return;
            try { _recorder.Call("cancel"); }
            catch (Exception e) { Debug.LogWarning($"[QuestCam] cancel failed: {e.Message}"); }
        }

        public long EncodedFrames => _recorder?.Call<long>("getEncodedFrames") ?? 0;
        public long DroppedFrames => _recorder?.Call<long>("getDroppedFrames") ?? 0;

        public void Dispose()
        {
            try { Cancel(); } catch { }
            try { _directBuffer?.Dispose(); } catch { }
            _directBuffer = null;
            _directPtr = IntPtr.Zero;
            _recorder?.Dispose();
            _recorder = null;
        }
    }
}
