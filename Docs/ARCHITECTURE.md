# QuestCam — стерео-камера для Meta Quest 3

Проект: `F:\work\unity\QuestCamera` · Unity **6000.3.19f1** · Meta XR SDK **209.0.0** · OpenXR · сайдлоад

## 1. Что даёт официальный SDK (исследование, ноябрь 2026)

| Возможность | Как реализуется официально | adb-хак? |
|---|---|---|
| Доступ к фронтальным RGB-камерам | **Passthrough Camera API (PCA)** — `Meta.XR.PassthroughCameraAccess` из пакета `com.meta.xr.mrutilitykit` (v74+, на v210 максимум **1728×1728**) | нет |
| **Одновременно левый + правый глаз** | два экземпляра `PassthroughCameraAccess` с `CameraPosition = Left/Right` (явно разрешено в API) | нет |
| Интринзики/поза камеры/таймстемпы | `Intrinsics`, `GetCameraPose()`, `Timestamp`, `GetFrameMetadata()` (v209+: экспозиция, ISO, фокус) | нет |
| Разрешение | `GetSupportedResolutions()`; просить конкретное, читать фактическое `CurrentResolution` | нет |
| Права | `horizonos.permission.HEADSET_CAMERA` + рантайм-запрос; в проекте: `OVRProjectConfig.isPassthroughCameraAccessEnabled = true` и `insightPassthroughSupport != None` | нет (adb `pm grant` только для отладки) |
| Запись видео | `MediaCodec` (HEVC/H.264) + `MediaMuxer` — своя Java-библиотека, аппаратный энкодер `c2.qti.hevc.encoder` (до 4K, 31–44 fps) | нет |
| Звук | `AudioRecord` → `MediaCodec AAC-LC` → тот же `MediaMuxer` | нет |
| Сохранение/шаринг | `MediaStore` (Movies/QuestCam, Pictures/QuestCam) + `Intent.ACTION_SEND` | нет |
| Просмотр POV «как видит пользователь» (с UI) | Media Projection API — другой путь, здесь не нужен | нет |

Важные ограничения и факты:
- PCA отдаёт картинку **уже**, чем полный FOV паскетrough (1280×960 / 1280×1280 / 1728×1728 — прямоугольник). Это нормально для камеры.
- Текстура PCA приходит **вертикально перевёрнутой** (флаг `flipPcaTextureVertically` в MRUK) — компенсация в шейдере композитинга (`_FlipY`).
- На устройстве есть **`c2.qti.mvhevc.encoder`** (`video/x-mvhevc`, до 4096×4096, 30 fps) — теоретически можно писать настоящий spatial video (MV-HEVC, как с iPhone). Это отдельная исследовательская задача (нужны vendor-ключи MediaFormat и корректный `hvcC` с двумя слоями), в v1 не используется.
- PCA официально позиционируется для CV/ML → приложение для сайдлоада, не для Store.

## 2. Архитектура приложения

```
App (сцена Main)
├── OVRCameraRig + OVRManager         — трекинг, стерео-рендер (OpenXR, Meta XR feature)
├── Systems
│   ├── CameraSystem                  — 2 × PassthroughCameraAccess (L/R), права, rebuild
│   ├── FrameComposer                 — упаковка L/R в один кадр (2D / SBS / OU)
│   ├── StereoVideoRecorder           — GPU→NV12 → MediaCodec → MP4 → MediaStore
│   └── PhotoCapture                  — кадр → JPEG → MediaStore
├── QuestCam_UI (world-space Canvas)  — видоискатель, настройки, галерея, просмотрщик
└── Pointers                          — луч контроллера → UGUI (GraphicRaycaster)
```

### Пайплайн видео
1. `PassthroughCameraAccess` отдаёт `RenderTexture` на каждый глаз (1728×1728).
2. `FrameComposer` собирает один кадр 3456×1728 (SBS) или 1728×3456 (OU) шейдером `QuestCam/Composite` — этот же кадр показывается в видоискателе (WYSIWYG).
3. `Nv12Converter` (compute `Nv12Convert.compute`) переводит RGBA → NV12 в одну R8-текстуру `[Y][CbCr]` с BT.601 limited range.
4. `AsyncGPUReadback` → `byte[]` → `Mp4Recorder.pushVideo(nv12, ptsUs, keyFrame)`.
5. Java: `MediaCodec` (Surface-less, byte buffer) + `AudioRecord`→AAC + `MediaMuxer`, CFR-пейсинг с дублированием кадров на стороне C#.
6. `Mp4StereoMetadata` вставляет box `st3d` в `moov` (stereo_mode 1 = OU, 2 = SBS), чтобы плееры понимали раскладку.
7. `MediaStoreHelper` публикует файл в `Movies/QuestCam` и отдаёт `content://` для шаринга.

### Раскладки
| Режим | Файл | Применение |
|---|---|---|
| 2D (L или R) | 1728×1728 | обычная съёмка |
| Стерео SBS | 3456×1728 | горизонтальная стереопара |
| Стерео OU | 1728×3456 | вертикальная стереопара |

## 3. Управление
- Курок контроллера — клик по UI (луч).
- **A** — снять фото / старт-стоп записи; **B** — назад/стоп; **X** — переключить раскладку; **Y** — галерея; **Menu** — вернуть панель перед собой.
- Стик вправо/влево — страницы галереи.

## 3.1 Что выяснилось на реальном устройстве (Quest 3, Horizon OS 210)

| Проверка | Результат |
|---|---|
| Обе камеры одновременно | работают: `Camera2ClientBase ... Camera Id 50/51` |
| Максимальное разрешение на этом билде ОС | **1280×1280** (список: до 1280×1080/1280×1280; 1728×1728 не отдаётся, хотя заявлено для v209+) |
| Интринзики | f≈867 px, principal point (642, 642) для 1280×1280 |
| Стереопара | подтверждена по SBS-кадру (реальный параллакс между половинами) |
| Энкодер | `QuestCamRecorder`: `submitted=133 muxed=133 dropped=0` (30 fps, HEVC, byte-buffer путь, без софт-фолбэка) |
| MP4 | H.265 2560×1280@30 + AAC-LC, `moov` в начале (faststart), box `st3d` вставляется и файл декодируется без ошибок (проверено ffmpeg -xerror) |
| Галерея | MediaStore `Movies/QuestCam` и `Pictures/QuestCam`, миниатюры через `MediaMetadataRetriever` |
| Рендер UI | проверен скриншотом HUD/галереи/просмотрщика (см. `_device/selftest/*.png`) |
| Зелёные полосы внизу кадра | были из-за неинициализированных строк NV12 при выравнивании слайса; исправлено: энкодер заполняется через `getInputImage()` с нейтральной заливкой (Y=16, CbCr=128) по всем строкам плоскости |

### Про 1728×1728 — окончательный вывод
`dumpsys media.camera` показывает `YCbCr_420_888` 1728×1728 и 3456×1728, но это конфигурации
**виртуальных камер 60 и 70** (`Device 3 maps to "60"`, `Device 4 maps to "70"`) — они не попадают
в `CameraManager.getCameraIdList()` стороннего приложения. Наш зонд (`com.questcam.CameraProbe`,
`Docs/camera-probe.json`) видит только `1, 50, 51`; у 50/51 Meta-теги читаются
(`camera_source=0`, `position=0/1`), а список размеров заканчивается на 1280×1280 —
**и с `android.permission.CAMERA`, и без него** (проверено: `has1728=false` в обоих случаях).

Вывод: 1728×1728 на этом билде ОС недоступен сторонним приложениям ни через MRUK, ни через нативный
Camera2 — поэтому переписывать захват на Camera2 ради 1728 смысла нет (это подтверждают и сторонние
Open Source реализации: MRUK-бэкенд даёт 1280×1280, нативный Camera2 — не больше).
Коммерческие приложения с «3456×1728» либо имеют партнёрский доступ к виртуальным камерам, либо
апскейлят 1280→1728 при кодировании. Наше приложение уже запрашивает 1728×1728 и автоматически
получит его, когда ОС откроет этот режим.

### Пасстхру и «воздушный» HUD
`OVRPassthroughLayer` работает как underlay, камеры рига — с прозрачным фоном, поэтому пользователь
видит реальный мир, а поверх плавает компактный док. Док позиционируется каждым кадром с
экспоненциальным сглаживанием (1.15 м вперёд, 12 см ниже уровня глаз), окна — по центру в 1.65 м и
«лениво» возвращаются, если пользователь отвернулся больше чем на 50°.

Требования сборки, обнаруженные по ходу:
- Meta OpenXR плагин **требует Linear** color space;
- часть включённых Meta OpenXR фич (Optimize Buffer Discards и др.) **только под Vulkan** → проект собран на Vulkan (GLES3 в списке как фолбэк);
- `MediaMuxer` на Horizon OS пишет `moov` **до** `mdat`, поэтому патчер `st3d` переписывает файл и правит `stco`/`co64` (иначе файл ломается);
- без надетого шлема система усыпляет устройство и приложение уходит в pause — для авто-тестов нужен цикл `input keyevent KEYCODE_WAKEUP`, а запись при паузе корректно финализируется по `OnApplicationPause`.

## 4. Отладка без «надевания» шлема
```powershell
adb install -r Builds\QuestCam.apk
adb shell pm grant com.questcam.app horizonos.permission.HEADSET_CAMERA
adb shell pm grant com.questcam.app android.permission.RECORD_AUDIO
adb shell am start -n com.questcam.app/com.unity3d.player.UnityPlayerActivity --es qc_cmd selftest
adb pull /sdcard/Android/data/com.questcam.app/files/selftest
```
`selftest` пишет `left.png`, `right.png`, `composite.png`, `selftest.txt` и (в полном режиме) 8-секундный клип.

## 5. Дорожная карта
- [x] v1: PCA L/R, композитинг, запись MP4 (HEVC/H.264 + AAC), фото, галерея, шаринг, настройки.
- [ ] v1.1: определение переворота кадра по факту, точная подгонка FOV видоискателя по интринзикам, стабилизация UI.
- [ ] v1.2: запись MV-HEVC (spatial video) через `c2.qti.mvhevc.encoder` + `sv3d/mvhd` метаданные.
- [ ] v1.3: ручная экспозиция/фокус (`GetFrameMetadata`, Camera2-контроль), водяной знак, таймлапс.
