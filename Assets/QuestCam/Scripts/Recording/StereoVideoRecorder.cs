using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace QuestCam
{
    /// <summary>
    /// Drives the stereo video recording: frames come from <see cref="FrameComposer"/>,
    /// are converted to NV12 on the GPU, read back asynchronously and pushed to the
    /// Android MediaCodec encoder at a constant frame rate.
    /// </summary>
    public class StereoVideoRecorder : MonoBehaviour
    {
        public enum State { Idle, Recording, Stopping, Error }

        public State Current { get; private set; } = State.Idle;
        public float ElapsedSeconds => Current == State.Recording
            ? (float)(Time.realtimeSinceStartupAsDouble - _startTime)
            : _lastDuration;

        public string LastError { get; private set; } = string.Empty;
        public string LastSavedName { get; private set; } = string.Empty;
        private long _encodedFrames;
        private long _droppedFrames;
        public long EncodedFrames => _bridge?.EncodedFrames ?? _encodedFrames;
        public string EncoderName => _bridge?.EncoderName ?? "n/a";
        public long FramesPushed { get; private set; }
        public long Readbacks { get; private set; }
        public long DroppedFrames => _bridge?.DroppedFrames ?? _droppedFrames;
        public bool IsRecording => Current == State.Recording;

        public event Action<string> Saved;      // content uri
        public event Action<string> Failed;

        private Mp4RecorderBridge _bridge;
        private Nv12Converter _nv12;
        private FrameComposer _composer;
        private AppSettings _settings;

        private string _tempPath;
        private int _width, _height, _fps;
        private long _frameDurationUs;
        private long _lastFrameIndex = -1;
        private double _startTime;
        private readonly System.Diagnostics.Stopwatch _clock = new();
        private float _lastDuration;
        private bool _readbackPending;
        private AsyncGPUReadbackRequest _readback;
        private byte[] _frameBytes;
        private bool _requestKeyFrame;

        public void Initialize(FrameComposer composer, AppSettings settings)
        {
            _composer = composer;
            _settings = settings;
        }

        public bool StartRecording()
        {
            if (Current == State.Recording || Current == State.Stopping) return false;
            if (_composer == null || _composer.Composite == null)
            {
                Fail("Кадр ещё не готов (нет изображения с камеры).");
                return false;
            }

            _bridge = new Mp4RecorderBridge();
            _nv12 = _nv12 ?? new Nv12Converter();

            _width = _composer.FrameSize.x;
            _height = _composer.FrameSize.y;
            if (_width % 2 != 0 || _height % 2 != 0)
            {
                Fail($"Неподдерживаемый размер кадра {_width}x{_height} (нужны чётные).");
                return false;
            }

            if (!_nv12.Ensure(new Vector2Int(_width, _height)))
            {
                Fail("Не удалось создать буфер NV12.");
                return false;
            }

            _fps = Mathf.Clamp(_settings.captureFps, 15, 60);
            _frameDurationUs = 1000000L / _fps;
            _lastFrameIndex = -1;
            _readbackPending = false;
            _encodedFrames = 0;
            _droppedFrames = 0;
            FramesPushed = 0;
            Readbacks = 0;
            _lastDuration = 0f;

            string dir = Path.Combine(Application.temporaryCachePath, "rec");
            Directory.CreateDirectory(dir);
            _tempPath = Path.Combine(dir, $"questcam_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
            if (File.Exists(_tempPath)) File.Delete(_tempPath);

            int bitrate = Mathf.Clamp(_settings.bitrateMbps, 5, 120) * 1000000;
            var error = _bridge.Start(_tempPath, _width, _height, _fps, bitrate, _settings.codec,
                _settings.recordAudio, _settings.audioSampleRate, _settings.audioChannels);
            if (!string.IsNullOrEmpty(error))
            {
                Fail($"Не удалось запустить кодировщик: {error}");
                _bridge.Dispose();
                _bridge = null;
                return false;
            }

            _startTime = Time.realtimeSinceStartupAsDouble;
            // Monotonic wall clock: Unity's realtime clock stops while the app is paused, which
            // used to compress the video timeline against the microphone's own clock.
            _clock.Restart();
            Current = State.Recording;
            LastError = string.Empty;
            Debug.Log($"[QuestCam] Recording {_width}x{_height}@{_fps} {_settings.codec} {_settings.bitrateMbps}Mbps, encoder={_bridge.EncoderName}");
            return true;
        }

        private void LateUpdate()
        {
            if (Current != State.Recording) return;
            if (_composer == null || _composer.Composite == null) return;

            if (_settings.maxClipSeconds > 0 && ElapsedSeconds >= _settings.maxClipSeconds)
            {
                StopRecording();
                return;
            }

            if (_readbackPending) return;

            _nv12.Convert(_composer.Composite, true);
            _readbackPending = true;
            _readback = AsyncGPUReadback.Request(_nv12.Output, 0, TextureFormat.R8, OnReadback);
        }

        private void OnReadback(AsyncGPUReadbackRequest request)
        {
            _readbackPending = false;
            if (Current != State.Recording) return;
            if (request.hasError)
            {
                Debug.LogWarning("[QuestCam] NV12 readback error");
                return;
            }

            Readbacks++;
            var data = request.GetData<byte>();
            if (_frameBytes == null || _frameBytes.Length != data.Length)
            {
                _frameBytes = new byte[data.Length];
            }
            data.CopyTo(_frameBytes);

            long nowUs = _clock.ElapsedTicks * 1000000L / System.Diagnostics.Stopwatch.Frequency;
            long index = nowUs / _frameDurationUs;

            if (_lastFrameIndex < 0)
            {
                _lastFrameIndex = 0;
                PushFrame(_lastFrameIndex * _frameDurationUs);
                return;
            }

            if (index <= _lastFrameIndex) return;

            // If we fell far behind (system pause, GC, encoder hiccup), jump the index forward
            // instead of trying to fill the whole gap: filling was capped, so the video timeline
            // used to lag further behind reality with every stall and drifted away from audio.
            if (index > _lastFrameIndex + 8)
            {
                _lastFrameIndex = index - 1;
            }

            // Otherwise keep the file constant-frame-rate: duplicate the newest frame for the
            // frame slots we missed while the GPU/readback was busy.
            long target = _lastFrameIndex + 6;
            if (index < target) target = index;
            while (_lastFrameIndex < target)
            {
                _lastFrameIndex++;
                PushFrame(_lastFrameIndex * _frameDurationUs);
            }
        }

        private void PushFrame(long ptsUs)
        {
            FramesPushed++;
            bool key = _requestKeyFrame;
            _requestKeyFrame = false;
            _bridge.PushDirect(_frameBytes, ptsUs, key);
        }

        public void StopRecording()
        {
            if (Current != State.Recording) return;
            if (_readbackPending) _readback.WaitForCompletion();
            Current = State.Stopping;
            _lastDuration = (float)(Time.realtimeSinceStartupAsDouble - _startTime);
            _readbackPending = false;

            string error = _bridge != null ? _bridge.Finish() : "recorder missing";
            _encodedFrames = EncodedFrames;
            _droppedFrames = DroppedFrames;
            _bridge?.Dispose();
            _bridge = null;

            if (!string.IsNullOrEmpty(error))
            {
                Current = State.Error;
                Fail($"Кодирование не завершилось: {error}");
                TryDelete(_tempPath);
                return;
            }

            if (!File.Exists(_tempPath) || new FileInfo(_tempPath).Length < 1024)
            {
                Current = State.Error;
                Fail("Файл записи пустой.");
                TryDelete(_tempPath);
                return;
            }

            string name = $"QuestCam_{DateTime.Now:yyyyMMdd_HHmmss}_{_settings.layout.ShortLabel()}_{_width}x{_height}";

            if (_settings.writeStereoscopicMetadata && _settings.layout.IsStereo())
            {
                try
                {
                    Mp4StereoMetadata.Apply(_tempPath, _settings.layout);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[QuestCam] Stereo metadata patch failed: {e.Message}");
                }
            }

            string uri = MediaStoreBridge.PublishVideo(_tempPath, name + ".mp4");
            if (string.IsNullOrEmpty(uri))
            {
                Current = State.Error;
                Fail("Не удалось сохранить видео в галерею устройства.");
                return;
            }

            TryDelete(_tempPath);
            LastSavedName = name;
            Current = State.Idle;
            Debug.Log($"[QuestCam] Saved video {name} -> {uri} ({_lastDuration:F1}s, frames={EncodedFrames}, dropped={DroppedFrames})");
            Saved?.Invoke(uri);
        }

        public void CancelRecording()
        {
            if (Current != State.Recording) return;
            if (_readbackPending) _readback.WaitForCompletion();
            Current = State.Stopping;
            _bridge?.Cancel();
            _bridge?.Dispose();
            _bridge = null;
            _readbackPending = false;
            TryDelete(_tempPath);
            Current = State.Idle;
        }

        private static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch { }
        }

        private void Fail(string message)
        {
            LastError = message;
            Current = State.Error;
            Debug.LogError($"[QuestCam] {message}");
            Failed?.Invoke(message);
        }

        private void OnDestroy()
        {
            try { _bridge?.Dispose(); } catch { }
            _bridge = null;
            _nv12?.Dispose();
        }
    }
}
