# QuestCam Java plugin (`com.questcam`)

Self-contained Android Java library that encodes **H.264/H.265 video (+ optional AAC audio)
into an MP4** on Meta Quest 3 (Horizon OS v210 / Android 14, arm64), plus a MediaStore /
share-sheet bridge. It is consumed from Unity C# through `AndroidJavaObject`; no Unity APIs,
no Kotlin, no external dependencies.

```
JavaPlugin~/
  build.ps1                     # compiles src -> ..\Assets\Plugins\Android\questcam.jar
  README.md                     # this file
  src/com/questcam/
    Mp4Recorder.java            # encoder + AAC + MediaMuxer pipeline
    MediaStoreHelper.java       # MediaStore publish/list/delete/thumbnail/share
  build/classes/                # transient build output (not shipped)
```

Output artifact: `Assets/Plugins/Android/questcam.jar` (classes only, never sources).

## Build

```powershell
cd F:\work\unity\QuestCamera\JavaPlugin~
powershell -ExecutionPolicy Bypass -File build.ps1
```

* `javac`/`jar`: `F:\Unity\hub\6000.3.19f1\Editor\Data\PlaybackEngines\AndroidPlayer\OpenJDK\bin`
  (verified: javac 17.0.18, emitting `-source 8 -target 8`, class file major version 52).
* Boot classpath: `C:\Users\79282\AppData\Local\Android\Sdk\platforms\android-34\android.jar`.
* Build dir: `JavaPlugin~\build\classes` (recreated every run unless `-SkipClean`).
* Exit code 0 on success, non-zero on any compile/package/verify failure. The script also
  fails if the jar contains no classes, contains `.java` entries, or is missing the two
  expected classes.

## API

### `com.questcam.Mp4Recorder`

| Member | Notes |
| --- | --- |
| `Mp4Recorder()` | No resources allocated until `start()`. |
| `String start(String outputPath, int width, int height, int fps, int bitRate, String codec, boolean withAudio, int audioSampleRate, int audioChannels)` | `codec` is `"hevc"` or `"h264"`. Returns **null** on success, else a human readable error. |
| `void pushVideo(byte[] nv12, long ptsUs, boolean requestKeyFrame)` | Copies the bytes into a pooled buffer and enqueues. Never blocks on the codec. |
| `String finish()` | Stops both pipelines, drains to EOS, writes the `moov` atom, releases everything. Blocks until the muxer is closed. Idempotent. Returns null on success. |
| `void cancel()` | Fast abort; the file is still finalised (best effort) so it is not left without `moov`. Does not delete the file. Idempotent. |
| `boolean isRunning()` | |
| `long getEncodedFrames()` | Video samples actually written to the muxer. |
| `long getDroppedFrames()` | Frames discarded because the 3-slot hand-off queue was full. |
| `String getLastError()` | Most recent problem (includes non-fatal audio warnings). |
| `String getEncoderName()` | MediaCodec name chosen for this session (diagnostics). |
| `int getConfiguredColorFormat()` | `21` = `COLOR_FormatYUV420SemiPlanar`, `2135033992` = `COLOR_FormatYUV420Flexible`. |

### `com.questcam.MediaStoreHelper` (all static, all take `Context` first, none throw)

| Member | Returns |
| --- | --- |
| `publishVideo(ctx, filePath, displayName)` | `content://` uri into `Movies/QuestCam` (IS_PENDING flow), source file deleted on success, else null |
| `publishImage(ctx, byte[] jpeg, displayName)` | `content://` uri into `Pictures/QuestCam`, else null |
| `copyToCache(ctx, uri, outPath)` | `"ok"` or an error string |
| `listMedia(ctx)` | JSON array (see below), newest first, max 500, else null |
| `share(ctx, uri, mimeType, title)` | null (always); chooser is posted to the UI thread |
| `deleteMedia(ctx, uri)` | `"ok"` or an error string |
| `createThumbnail(ctx, uri, outJpegPath, frameTimeUs)` | `"ok"` or an error string |
| `getAppExternalDir(ctx)` | `ctx.getExternalFilesDir(null)` absolute path, else null |
| `getDeviceInfo()` | `{"model":"Quest 3","sdkInt":34,"osVersion":"14"}` |

#### `listMedia` JSON contract

Case-sensitive keys, lowercase first letter (directly deserialisable with Unity's
`JsonUtility`). `isVideo` is a real JSON boolean; all other numbers are integers.

```json
[{"uri":"content://media/external/video/media/1234",
  "name":"QuestCam_20261127_103000.mp4",
  "mime":"video/mp4",
  "size":12345678,
  "dateAdded":1764234600,
  "durationMs":12500,
  "width":1920,
  "height":1080,
  "isVideo":true}]
```

| key | type | notes |
| --- | --- | --- |
| `uri` | string | content:// uri (JSON-escaped) |
| `name` | string | `DISPLAY_NAME` |
| `mime` | string | falls back to `video/mp4` / `image/jpeg` |
| `size` | long | bytes, 0 when the column is absent/null |
| `dateAdded` | long | seconds since epoch (`DATE_ADDED`) |
| `durationMs` | long | video only, 0 for images / missing column |
| `width` / `height` | int | 0 when the column is absent/null |
| `isVideo` | bool | true for the video collection |

Missing `DURATION`/`WIDTH`/`HEIGHT` columns are probed with `getColumnIndex` + `isNull`, and
the whole query is retried with a reduced projection if the provider rejects a column.

## Design notes

* **Byte-buffer encode only, zero Surface.** Encoder selection walks
  `MediaCodecList(ALL_CODECS)` for encoders with the requested MIME, a `VideoCapabilities`
  that reports the requested W×H, and either `COLOR_FormatYUV420SemiPlanar` (preferred) or
  `COLOR_FormatYUV420Flexible`. Hardware (`isHardwareAccelerated()`) scores +1000, names
  containing `c2.qti` +500, semi-planar +200. Configured with
  `KEY_MAX_INPUT_SIZE = W*H*3/2`, `KEY_I_FRAME_INTERVAL = 1`, and VBR when
  `EncoderCapabilities.isBitrateModeSupported(VBR)`, else CBR.
* **Zero-copy hand-off.** `pushVideo` does one `System.arraycopy` into one of 4 pooled
  `byte[]` buffers (each `W*H*3/2`) and enqueues a reference. The Unity side can (and
  should) reuse a single preallocated array — the data is already copied by the time
  `pushVideo` returns. Buffers return to the pool after `queueInputBuffer`.
* **Bounded queue + drop policy.** The queue holds 3 frames. If the pool is exhausted the
  oldest queued frame is dropped and `getDroppedFrames()` is incremented, so the Unity
  thread can never be stalled by the encoder.
* **CFR pacing is the caller's job.** The recorder does not synthesise frames or insert
  duplicates; `KEY_FRAME_RATE` is just a hint. Push frames at the rate you want, with
  monotonically increasing `ptsUs`.
* **PTS.** `ptsUs` is treated as the caller's monotonic microsecond clock and is written to
  the muxer unchanged (clamped to `last+1` per track to satisfy MediaMuxer). Audio uses
  `System.nanoTime()/1000` captured in `start()` as origin; per-buffer audio PTS come from
  `AudioRecord.getTimestamp(TIMEBASE_MONOTONIC)` when the value is sane (within 200 ms of
  the sample clock), otherwise from the accumulated sample count. A single, bounded
  alignment term (latched from the first video frame) is applied to the **audio clock
  only**, so audio stays on the caller's timeline even if Unity's t=0 is taken a few
  hundred ms before/after `start()`.
* **Audio.** `AudioRecord` with `VOICE_RECOGNITION` (falls back to `MIC`), 16-bit PCM, a
  buffer of `4 × minBufferSize`, `AUTO` media type equivalent; AAC-LC at 128 kbps stereo /
  96 kbps mono on a second muxer track. Audio failure is non-fatal: the session continues
  video-only and `getLastError()` reports why.
* **Thread safety.** One lock guards `start`/`finish`/`cancel`; a separate lock serialises
  every `MediaMuxer` call (`addTrack`/`start`/`writeSampleData`/`stop`) because both track
  threads share one muxer. Joins all use timeouts and then force `codec.stop()`/`release()`,
  so `finish()`/`cancel()` cannot hang forever.
* **Defensive.** Every public method catches `Throwable`; no API newer than 24 is used
  without an `SDK_INT` guard; the muxer start is gated on both tracks being registered.

## Known limits / risks

1. **Byte-buffer support is the hard constraint.** Some Qualcomm `c2.qti.*` encoders
   advertise only `COLOR_FormatSurface`. If so, selection falls back to whichever encoder
   does accept semi-planar/flexible YUV (often the software `c2.android.*` encoder). Inspect
   `getEncoderName()`/`getConfiguredColorFormat()` on device.
2. **HEVC availability.** Assumes an HEVC encoder that accepts byte-buffer YUV exists; if
   not, `start()` returns an error string instead of silently degrading to H.264.
3. **Frames encoded before the muxer starts are discarded** (they cannot be written until
   both tracks are registered). Typically only the first 1–2 frames; they are not counted in
   `getDroppedFrames()`.
4. **Audio clock**: if `AudioRecord.getTimestamp` is unavailable or implausible, the sample
   count clock is used, which drifts with the audio hardware clock over very long
   recordings (a few ms per hour).
5. **NV12 is assumed limited-range BT.601**, as handed over by the caller. No colour
   conversion, no range conversion, no rotation/flip.
6. `finish()` can block for a few hundred ms (drain + `moov` write); call it off the Unity
   main thread or accept the hitch. A stuck hardware encoder can add up to ~8 s before the
   forced-stop path is taken.
7. `cancel()` leaves the partial file on disk; delete it from C# if unwanted.
8. Thumbnails require the uri to be readable by `MediaMetadataRetriever`/`BitmapFactory`
   (our MediaStore entries are).
