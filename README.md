# Illogic

A small Windows tray app for your desk setup, with no Logitech software needed. It turns your **Logitech Litra** light on when your camera starts and off when it stops. It controls the light and your webcam's picture settings. It handles the main settings of a Logitech mouse and keyboard. And it gives your microphone broadcast-style voice effects, like Blue VO!CE in G HUB.

![Light page](docs/light.png)

## Why?

Logi Tune's *Smart Activation* stopped working on recent Windows 11 builds. Older tools detect "camera on" from the privacy registry (`CapabilityAccessManager\ConsentStore\webcam`), which current Windows builds no longer update reliably. Illogic uses Windows' **Media Foundation Sensor Activity Monitor** instead: Windows notifies it as soon as any app starts or stops streaming from a camera. It works with Zoom, Teams, Discord, browsers, OBS and everything else.

## Features

- **Smart activation**: the light turns on when any app starts using a camera, and off when it stops, after a delay you choose.
- **Light control**: power, brightness and colour temperature (2700–6500 K). Use the settings window, or click the tray icon for live sliders.
- **Presets**: set the light with one click, from the settings window or the tray menu. Save the light as you have it as a new preset, or rename, update or delete one. A preset can set the colour alone, or the brightness too.
- **Camera preview**: watch yourself on camera while you tune the light or the picture. With smart activation on, the light comes on with the preview, just as it will in a call. The camera only runs while the preview switch is on.
- **Webcam settings**: brightness, contrast, saturation, hue, sharpness, white balance, exposure, gain, backlight compensation, zoom, focus, pan and tilt, with Auto where the camera supports it. Your values are re-applied whenever the camera reconnects.
- **Voice effects**: low cut, de-popper, noise gate, mud cut, compressor, bass, presence and air, de-esser and a look-ahead limiter, with nine presets: Natural, Broadcast, Warm radio, Bright podcast, Streaming, Smooth, Higher voice, Late night and Noisy room. Other apps hear the result through [VB-CABLE](https://vb-audio.com/Cable/), a free virtual microphone. Live meters show the input, output and gain reduction.
- **Noise removal**: Windows' AI noise suppression takes fans, typing and room noise out of your mic before the effects run. It's part of Windows' Voice Clarity, and Illogic turns it on only for its own copy of your mic, so other apps don't change. The switch is greyed out when Windows doesn't offer it for your mic.
- **Test your voice**: record five seconds and play them back in a loop. Switch between the effects and the original, change presets, or turn Noise removal on and off while it plays. The clip stays in memory and is never saved.
- **Microphone level and mute**: Windows' input level for your mic, beside the effects. **Automatic level** turns it down at once when your voice gets too loud and up slowly when it's too quiet, and the page warns you when the mic overloads.
- **Ignore list**: apps whose camera use shouldn't trigger the light.
- **Mouse and keyboard settings** for Logitech devices on a Unifying receiver: pointer speed (DPI), SmartShift and how easily it frees the wheel, scroll direction for the main and thumb wheels, Fn lock, the keyboard layout (Windows or Mac), and turning off keys such as Caps Lock or the Windows key. A setting only shows up if the device supports it. Your choices are applied again whenever a device wakes up or reconnects.
- **Keyboard layout**: a keyboard you also use with a Mac can come back set up for Mac keys. Each time it connects to this PC, Illogic sets it back to Windows, or to the layout you picked.
- **Change what buttons and keys do**: click a button on a drawing of your mouse, or a key on a drawing of your keyboard. Then pick its new job: a key combination, a media or Windows action, an Illogic action, or an app or website to open. Pick the drawing that looks most like your keyboard: the ERGO K860, a standard keyboard, or a laptop keyboard. The mouse buttons and the K860's own keys (F1 to F12, print screen, calculator, menu and lock) change on the device itself. Every other key changes on any keyboard while Illogic is running, and that includes the Copilot key.
- **Battery levels** for your mouse and keyboard in the tray menu and tooltip. You get a warning when one drops to 10%.
- **Starts with Windows**, quietly in the tray.
- **Looks at home on Windows 11**: Mica backdrop, your accent colour, dark or light mode (it switches live with Windows), and sharp text on every monitor, including mixed-DPI setups.
- **Native on Windows on ARM**: there is a separate ARM64 build for Snapdragon PCs, so nothing runs under emulation.
- One small `.exe` with no installer, no runtime to install and no background services.

![Camera page](docs/camera.png)

## Supported devices

| Device | Support |
| --- | --- |
| Logitech Litra Glow | ✅ Tested |
| Logitech Litra Beam | ✅ Same protocol (untested) |
| Logitech Litra Beam LX, other lights | ❌ Not yet (contributions welcome) |
| Logitech MX Master 3 and ERGO K860 on a Unifying receiver | ✅ Tested |
| Other Logitech mice and keyboards on a Unifying receiver | Should work for the settings they support (untested) |
| Logi Bolt receivers, Bluetooth and Lightspeed | ❌ Not yet |
| Microphones | Voice effects work with any microphone. Tested with the classic Blue Yeti. |
| Webcams | Smart activation works with any camera. Picture settings work with any standard USB (UVC) webcam. Tested with the OBSBOT Meet 2. |

Requires Windows 10 (2004 or later) or Windows 11. Developed on Windows 11 build 26200. The Mica backdrop needs Windows 11 22H2 or later; older versions get a plain background. The ARM64 build needs Windows 11.

## Install

1. Download the app from the [latest release](../../releases/latest):
   - `Illogic.exe` for ordinary (x64) PCs
   - `Illogic-arm64.exe` for Windows on ARM (Snapdragon) PCs
2. Put it somewhere permanent, for example `%LOCALAPPDATA%\Programs\Illogic\`.
3. Run it. The app is unsigned, so Windows SmartScreen may warn you: click **More info → Run anyway**. You can also build it yourself from source (see below).
4. Click the tray icon and choose **Settings…** to open the settings window. Turn on **Start with Windows** on the General page.

If Logi Tune is installed, quit it or turn off its Smart Activation so the two apps don't fight over the light.

Logi Tune and Logi Options+ also manage the mouse and keyboard. They put back most of their own settings a moment after another app changes them. While one of them is running, the **Mouse & keyboard** page says so. Quit it to use those settings here. Battery levels work either way.

### Install from source

To install Illogic like a regular app, build it and run `install.ps1`:

```powershell
.\build.ps1 -Platform arm64   # or .\build.ps1 on an x64 PC
.\install.ps1
```

The script copies the build that suits your PC to `%LOCALAPPDATA%\Programs\Illogic`. It adds Illogic to the Start menu and to **Settings > Apps > Installed apps**, where you can uninstall it. It needs no admin rights. Run it again to update. `.\install.ps1 -Uninstall` removes the app but keeps your settings.

### Voice effects

1. Install [VB-CABLE](https://vb-audio.com/Cable/). On a Snapdragon PC, use its ARM64 driver. Restart when it asks.
2. On the Microphone page, pick your microphone, set **Send to** to **CABLE Input**, and turn on **Voice effects**.
3. In Teams, Zoom or Discord, choose **CABLE Output** as the microphone.

Set your mic's gain so that your voice peaks in the green band on the input meter. In Zoom, turn off **Automatically adjust microphone volume**, or it will undo some of the effects' levelling.

## Build from source

```powershell
.\build.ps1
```

This uses the C# compiler that ships with Windows (.NET Framework 4.8), so there's nothing to install. The output is `bin\Illogic.exe`.

For a native Windows on ARM build:

```powershell
.\build.ps1 -Platform arm64
```

The output is `bin\Illogic-arm64.exe`. The compiler that ships with Windows can't target ARM64, so this needs the Roslyn compiler from the [.NET SDK](https://dot.net) or Visual Studio. The app itself still runs on the .NET Framework that is part of Windows. (`-Platform x64` works the same way.)

To try the interface without touching anything, start the app with `--preview`. Nothing is sent to the light, the camera, the mouse or the keyboard, and no settings are saved. `--dark` and `--light` override the Windows theme.

## How it works

| Part | File |
| --- | --- |
| Camera detection (Media Foundation sensor activity monitor, registry fallback) | `src/SensorMonitor.cs`, `src/CameraUsage.cs` |
| Litra control over raw HID | `src/Litra.cs` |
| Webcam settings through DirectShow (`IAMVideoProcAmp` / `IAMCameraControl`) | `src/UvcCamera.cs` |
| Live camera preview (Media Foundation source reader) | `src/CameraFeed.cs` |
| Logitech HID++ messages through the Unifying receiver (raw HID) | `src/Hidpp.cs` |
| Mouse and keyboard features, battery levels, and re-applying settings when a device reconnects | `src/LogiDevices.cs` |
| Changing buttons and keys: the keyboard hook, the actions and sending keys | `src/Remap.cs` |
| Mouse and keyboard drawings | `src/DeviceArt.cs` |
| The button and key cards on the Mouse & keyboard page | `src/SettingsForm.Remap.cs` |
| Tray app and smart activation logic | `src/TrayApp.cs` |
| Tray menu sliders | `src/TrayMenu.cs` |
| Sound devices, Windows input level and mute, and Windows' noise removal (WASAPI) | `src/AudioDevices.cs` |
| Voice effects and presets | `src/VoiceChain.cs` |
| Live effects engine, test recording and looping playback | `src/VoiceEngine.cs` |
| Automatic input level | `src/AutoLevel.cs` |
| Settings window and custom controls | `src/SettingsForm.cs`, `src/Controls.cs` |
| Theme, Mica backdrop and drawing (controls render with an alpha channel so the backdrop shows through) | `src/Ui.cs` |
| Per-user install, Start menu entry and uninstaller | `install.ps1` |

Settings and the log are stored in `%APPDATA%\Illogic\`. The first time it runs, Illogic copies your SmartCamLight settings and takes over its Start with Windows entry.

## Limitations

- OBSBOT-specific features (AI tracking and framing, HDR, gestures) use a private vendor protocol. Use OBSBOT Center for those.
- The camera's own picture settings are standard UVC controls. What's available depends on the camera.
- Hi-res scrolling isn't offered. The MX Master 3's wheel can report finer steps, but Windows doesn't scale them for this mouse, so pages would scroll far too fast.
- Keyboard backlight and extended DPI settings aren't built yet, as there was no device to test them on.
- Gestures (holding the gesture button while you move the mouse) and per-app profiles aren't built. [docs/remapping-design.md](docs/remapping-design.md) sketches how they could work.
- The K860's Easy-Switch and battery keys can't be changed, as the keyboard handles them itself.
- Keys changed for every keyboard only work that way while Illogic is running.
- The app never sends firmware updates or pairing commands. Use Logitech's own software to pair a new device.

## Credits

Illogic is based on [SmartCamLight](https://github.com/Alvaroer412/SmartCamLight) by Alvaroer412.

The voice presets follow published broadcast, podcast and streaming practice from NPR, Sound On Sound, iZotope, Waves, OBS and SoundGirls. The compressor is the soft-knee design of Giannoulis, Massberg and Reiss (2012), and the filters come from Robert Bristow-Johnson's Audio EQ Cookbook.

The Litra HID commands were first documented by the open-source community, notably [timrogers/litra](https://github.com/timrogers/litra). The mouse and keyboard support follows the HID++ details in [Solaar](https://github.com/pwr-Solaar/Solaar), the open-source Logitech device manager for Linux.

## License

[MIT](LICENSE)

*Not affiliated with Logitech, Blue, VB-Audio or OBSBOT. Product names are trademarks of their respective owners.*
