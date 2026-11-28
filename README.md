# QuestCam — стерео-камера для Meta Quest 3

Приложение снимает фото и видео **с двух фронтальных RGB-камер** (левый/правый глаз) через официальный
**Passthrough Camera API**, показывает «воздушный» HUD поверх пасстхру, склеивает кадры в 2D / SBS / OU
и пишет MP4 аппаратным HEVC/H.264 + AAC через Android MediaCodec/MediaMuxer. Без adb-хаков для съёмки.

Стек: Unity **6000.3.19f1**, Meta XR SDK **209.0.0** (MRUK `PassthroughCameraAccess`), OpenXR, Vulkan, Linear.

По умолчанию приложение выбирает максимальный квадратный размер из списка камеры.
В 2D открывается только выбранный глаз, в SBS и OU — обе камеры, размер выбирается из их общего списка.
При ошибке запуска большого размера в авторежиме приложение один раз пробует 1280×1280, если камеры объявили этот режим.
Ручной выбор доступен в настройках. В logcat строки `[QuestCam] Opening` и `Cameras ready at` показывают запрос и фактический результат.

## Интерфейс

- **Док внизу поля зрения**: `ВИДЕО/ФОТО`, строка параметров, круглый затвор,
  `Галерея`, `Настройки`. Позиция — 1.20 м вперёд и 30 см ниже уровня глаз, док плавно следует за взглядом.
- **Во время записи док исчезает**: остаётся маленькая «пилюля» с таймером и кнопкой «стоп».
- **Реальный мир виден** — пасстхру как underlay, камеры рига с прозрачным фоном.
- **Настройки и Галерея — отдельные окна** с выпадающими списками (без «тыканья до нужного значения»).
- **Просмотрщик** фото/видео с 3D-режимом, «Поделиться» (системный chooser) и удалением.
- Опционально — **видоискатель** (плавающая панель), по умолчанию скрыт.

Управление: луч + курок; `A` — снять/старт-стоп, `B` — назад/закрыть выпадашку, `X` — раскладка,
`Y` — галерея, `Menu` — вернуть док перед собой.

## Что проверено на устройстве (Quest 3, Horizon OS 210)

| Проверка | Результат |
|---|---|
| Обе камеры одновременно | `Camera2ClientBase ... Camera Id 50/51` |
| Стереопара | подтверждена по SBS-кадру (реальный параллакс) |
| Предел разрешения | **1280×1280 на глаз** (1728×1728 запрашивается, платформа отдаёт 1280×1280) |
| Энкодер | HEVC 2560×1280@30 через Surface/EGL: реальная запись **202 кадра / 6.73 с = 30 fps** |
| MP4 | `moov` в начале, box `st3d` вставляется, файл декодируется ffmpeg без ошибок |
| Фото | `Pictures/QuestCam/…jpg` 2560×1280 → `content://…/images/media/…` |
| Шаринг | открывается системный chooser |
| Вертикальная стереопара | клип `…_OU_1280x2560.mp4`, `st3d.stereo_mode=1` |
| Горизонтальная стереопара | клип `…_SBS_2560x1280.mp4`, `st3d.stereo_mode=2` |
| Галерея | список, миниатюры, страницы, просмотрщик |
| Пасстхру + запись одновременно | работает |
| Кадр в записи не чёрный | автопроверка `video-check.txt`: `brightness=36.9 size=2560x1280` |
| UI в режиме записи | только «пилюля» с таймером и красной кнопкой «стоп» (`Docs/screenshots/dock.png`) |

### Производительность: byte-buffer vs Surface

Первая версия отдавала кадры в энкодер через `ByteBuffer` (NV12 в `MediaCodec`) — **~11 fps** на 2560×1280:
Qualcomm C2 гоняет byte-buffer кадр через CPU-путь. Плюс маршаллинг 5 МБ массива через JNI стоил
**163 мс на кадр** (замерено бенчмарком `qc_cmd bench`).

Сейчас: кадр пишется в **direct ByteBuffer** (JNI-копии нет, 1.1 мс) и рендерится **прямо в Surface
энкодера через EGL/GLES2** (`EglRenderer`): NV12 → GL-текстуры (`LUMINANCE` + `LUMINANCE_ALPHA`) → шейдер
YUV→RGB → `eglSwapBuffers` с `eglPresentationTimeANDROID`. Результат — 30 fps в реальной записи.
Аудио стартует на первом видеокадре, чтобы дорожки имели общую нулевую точку.
Если EGL не поднимется, `start()` один раз перезапускается в byte-buffer режиме — лучше медленно, но с картинкой.

### Что показал предыдущий замер

`dumpsys media.camera` показывает `YCbCr_420_888` 1728×1728 и 3456×1728, но это конфигурации
**виртуальных камер 60/70** (`Device 3 → 60`, `Device 4 → 70`), которые не выдаются сторонним приложениям.
Зонд `com.questcam.CameraProbe` (`qc_cmd probe`) видит только камеры `1, 50, 51`; у 50/51 Meta-теги читаются
(`camera_source=0`, `position=0/1`), а список размеров заканчивается на 1280×1280 — и с
`android.permission.CAMERA`, и без него. Фактический размер приложение читает из `CurrentResolution`. Результат нового режима выбора на этом шлеме требует повторной проверки.

### Известные ограничения

- **Хвост аудио.** В авто-тестах без надетого шлема система усыпляет устройство, приложение уходит
  в паузу и запись финализируется досрочно — при этом аудиодорожка оказывается на ~0.8 с длиннее
  видео. На надетом шлеме пауз нет; если хвост всё же проявится, это следующий пункт для правки
  (дренаж очереди кадров перед EOS).
- **1280×1280 на глаз** — максимум в сохранённом замере на этом устройстве.

## Сборка

1. Открыть папку проекта в Unity 6000.3.19f1 (Android Build Support, IL2CPP, ARM64).
2. `QuestCam -> Configure Project` — Player/XR/OVRProjectConfig + сцена `Assets/QuestCam/Scenes/Main.unity`.
3. `QuestCam -> 3. Build APK` → `Builds/QuestCam.apk`.

Из командной строки:

```powershell
powershell -File Tools\run-unity.ps1 -LogFile build.log -ExtraArgs "-executeMethod QuestCam.Editor.QuestCamBuild.BuildApk"
```

Java-библиотека энкодера (если меняли исходники):

```powershell
cd JavaPlugin~
powershell -ExecutionPolicy Bypass -File build.ps1   # → Assets/Plugins/Android/questcam.jar
```

## Установка и проверка на устройстве

```powershell
powershell -File Tools\install-and-launch.ps1            # поставить и запустить
powershell -File Tools\verify.ps1 -Mode selftest         # авто-проверка без шлема
```

Скрипт `verify.ps1` ставит APK, выдаёт разрешения (`horizonos.permission.HEADSET_CAMERA`, `RECORD_AUDIO`),
запускает приложение с `qc_cmd`, собирает logcat и вытаскивает артефакты.

Команды `qc_cmd`:
`dump` — PNG левого/правого/собранного кадра и HUD, `selftest` — то же + 8-секундная запись,
`record` — запись + автопроверка кадра (`video-check.txt`: `brightness=… size=…`),
`photo` — фото + список MediaStore + шаринг, `gallery` — галерея и просмотрщик,
`ui` — скриншоты дока/настроек/выпадашки, `probe` — перечисление камер и их размеров,
`bench` — бенчмарк энкодера без камеры.

Артефакты: `/sdcard/Android/data/com.questcam.app/files/selftest/`.

## Структура

```
Assets/QuestCam/
  Scripts/Core       AppBootstrap (+ .Settings), CameraSystem (2×PCA), FrameComposer,
                     AppSettings, StereoLayout, SettingDescriptor, SelfTest
  Scripts/Recording  StereoVideoRecorder, Nv12Converter, Mp4RecorderBridge, PhotoCapture
  Scripts/Storage    MediaStoreBridge, GalleryItem, Mp4StereoMetadata (st3d)
  Scripts/UI         AppUI (+ .Settings), UiKit (скруглённые панели/кнопки), XrUiPointer
  Resources/QuestCam Composite.shader, Nv12Convert.compute, StereoPreview.shader
  Editor             QuestCamSetup, QuestCamBuild, QuestCamTools, AndroidManifestPostProcessor
JavaPlugin~/         Mp4Recorder.java, EglRenderer.java, MediaStoreHelper.java,
                     CameraProbe.java, build.ps1
Tools/               run-unity.ps1, verify.ps1, install-and-launch.ps1, test-on-device.ps1
Docs/                ARCHITECTURE.md
```

## Технические заметки

- Проект в **Linear** (требование Meta OpenXR) и на **Vulkan** (часть Meta-фич только под Vulkan,
  GLES3 в списке фолбэком). Композитный кадр хранит display-referred sRGB: `Composite` кодирует,
  `StereoPreview` декодирует для UI, YUV считается уже из sRGB-значений.
- Текстура PCA приходит перевёрнутой по Y — правится настройкой «Ориентация камеры».
- NV12 заполняется через `getInputImage()` с нейтральной заливкой (Y=16, CbCr=128) по всем строкам
  плоскости — иначе при высоте некратной 16 внизу появлялись зелёные полосы.
- `MediaMuxer` на Horizon OS пишет `moov` до `mdat`, поэтому патчер `st3d` переписывает файл и правит
  `stco`/`co64`; проверено декодированием ffmpeg.
- Включён `allowUnsafeCode` — нужен для `AndroidJNI.GetDirectBufferAddress` (zero-copy подача кадров).
