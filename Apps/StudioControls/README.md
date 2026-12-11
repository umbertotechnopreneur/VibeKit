> - **File name** `README.md`
> - **Full path** `E:\vibekit\Apps\StudioControls\README.md`
> - **Path relative to the VibeKit repository root** `Apps/StudioControls/README.md`

# Studio Controls

A native control desk for local OBS Studio demonstrations: scenes, recording,
screen details, independent vignettes and project cards. Studio Controls belongs
to [VibeKit](https://github.com/umbertotechnopreneur/VibeKit) and is maintained as
an independent desktop utility under `Apps/StudioControls`.

The Linux application is GTK 4/Python. The Windows 11 edition uses .NET 10 and
WinUI 3, with a shared, UI-independent .NET core. Windows compilation and synthetic
checks are reported separately from validation on real Windows hardware. macOS
is not supported.

## Interface languages

Choose Italiano, English, Tiếng Việt, Français, Deutsch, 한국어, 中文 (Simplified
Chinese) or 日本語 from the native header dropdown. The choice is saved locally.
Switching language updates controls, messages and accessibility labels in place;
it does not reconnect OBS, change recording, rename sources or translate your
project text/cards. Technical error details retain their original language.
Linux CJK interface text uses the distribution's font fallback; the Debian package recommends
`fonts-noto-cjk`. No font binaries or translation services are bundled.

The native adapters use `Shared/ui-translations.json`. Keep every message complete
for all eight language codes, in the catalog's declared order. Protocol identifiers
and editable values must never pass through the presentation translator.

## What it controls

- Twelve scenes: Test card, Intro, That's me, Software Demo, Screen Only, Detail,
  Comparison A/B, Chapter, Hardware Demo, On the Table, Thank you and Privacy.
- Explicit recording start/stop, pause/resume, microphone and desktop mute.
- Screen-only zoom and horizontal/vertical framing, reset and three presets.
- Independent screen/webcam/hardware vignette switches and intensity.
- A workflow editor and live desk on Windows and Linux with a scene sequence, timed steps, offline rehearsal and OBS playback.
- Webcam zoom, pan, tilt and framing presets through the platform's camera API.
- Project name, eyebrow, subtitle, description, up to three displayed links,
  project logo, chapter/comparison labels, optional VibeWare branding and intro cue.
- Light, Dark and System appearance. Scene icons are individually coloured,
  titles bold and subtitles single-line. Controls retain native accessibility.
- Local bounded logs and explicit diagnostic export. No cloud telemetry or
  additional preview/video capture stream.

The application never starts OBS, recording or a recording resume automatically.
Failed mutations are not replayed. Rendering cards leaves recording controls
available; closing the controller does not stop or resume OBS.

## Running a live session

1. In the workflow editor, arrange the scenes and set each duration. Rehearse the sequence locally. Rehearsal uses the local clock and leaves OBS untouched.
2. In OBS, select the collection and verify the capture sources and microphone. Connect Studio Controls. Use **Check workflow** to check the selected sequence against OBS. If a scene is missing, review the indicated step and repeat the check.
3. Open **Live desk**. **On air** shows the scene confirmed by OBS. The next scene and timer follow the active workflow. Use **Hide video** to switch to the Privacy scene. The microphone keeps its current mute state, so check its indicator separately.
4. To finish a recording, press **Stop and save** once. The desk acknowledges the request immediately, then shows the confirmed outcome and the file path when OBS supplies it. If the connection drops after dispatch, check the recording indicator in OBS. Reconnect to read current state before deciding whether another Stop is needed.

The [shared model and command flow](Shared/README.md) describe ownership, deadlines and the difference between a pending request and a confirmed OBS action.

## Start on Linux

Install Python 3, GTK 4/PyGObject, Pillow, DejaVu fonts and OBS through your Linux
distribution. GTK uses the same Studio Controls core as WinUI. Install Microsoft
.NET Runtime 10 for your Linux architecture separately. The source build needs
the .NET 10 SDK. [Microsoft runtime downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

```sh
python3 scripts/install-linux.py
```

The installer creates a versioned per-user application and desktop launcher. It
never starts the panel, OBS, a capture or a desktop session. Open Studio Controls
from the applications menu. For source development, run:

```sh
python3 scripts/build_core_host.py
GDK_BACKEND=x11 python3 Linux/controlli-brio.py
```

Generated project cards go to per-user working storage, not to this checkout.
Configuration uses the
`~/.config/umbertogiacobbi/` files; see `Linux/QUICK-START.txt` for details.

## Build on Windows 11

Install the .NET 10 SDK and Windows SDK. From PowerShell 7:

```powershell
./scripts/Build-Windows.ps1 -Configuration Release -Verify -Package -WixPath <path-to-wix.exe-or-wix.dll>
```

Run `artifacts/windows-x64/StudioControls.Windows.exe`. Configure OBS's local
WebSocket connection and use Connect. Windows connection passwords are encrypted
for the current user with DPAPI; they are not portable plaintext files.

The build uses locked dependencies and a fresh publish folder. The default paths
retain the current publish for each configuration and channel. For a custom
`-OutputDirectory`, choose a new or empty directory. `-Package` creates the local MSI; public builds also create the portable ZIP.
Use `-Architecture x64` or `-Architecture arm64` for the matching Windows processor.
The current local Release MSI is in `artifacts/installers/local/windows-<architecture>/`. Debug and public
packages use their own directories under `artifacts/installers/`.
Run the MSI, then open Studio Controls from Start. The installer includes WinUI
components, generic assets, the sanitized scene template and licences. It requires
the shared Microsoft .NET Runtime 10.0 for the selected architecture. If a compatible runtime
is already installed, run the MSI directly. Otherwise, install the matching runtime
separately and run the MSI. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
No Python installation is required on Windows. The language flags are bundled
from [flag-icons 7.5.0](https://github.com/lipis/flag-icons/releases/tag/v7.5.0)
under the MIT license in the Windows Flags directory.

The package command builds a per-user MSI with WiX 5.0.2 and Python 3.
The local channel signs the application and MSI with the VibeWare development
certificate. Use `-Channel public` for the unsigned public build.
The installer uses the [VibeKit installer layout](../../docs/installers/README.md),
adds a Start menu shortcut, and supports major upgrades. Preferences
and generated project data remain in LocalAppData on uninstall. Increase the
project version for each installer update.

CI runs the isolated native `--ui-smoke` check on the native x64 and ARM64 runners. The packaging step verifies the apphost and native WinUI library for each target.

```powershell
./scripts/Test-WindowsPackage.ps1
./scripts/Package-Windows.ps1 -WixPath <path-to-wix.exe-or-wix.dll>
```

The packager validates the clean-build hash manifest and rejects changed or extra
files. It excludes preferences, project data, logs, symbols and verification reports.


## Import the scene package

Use OBS Studio 33 for the packaged collection. OBS 28 or later includes the
WebSocket protocol used by the controller. Enable password authentication in
Tools → WebSocket Server Settings. Keep it local to the computer unless you
intentionally configure remote access.

The Windows setup action prepares a **new import file** and opens its location.
Import that JSON using OBS's Scene Collection → Import menu. The bundled
collection starts on Privacy, with global audio muted and capture devices
unassigned. Select the display, webcams, microphone and desktop output in OBS's
source properties, then enable the sources/audio you intend to use.

A Python alternative, using only bundled files:

```sh
python3 scripts/prepare-scenes.py --platform linux --output /tmp/studio-scenes.json
```

Use `--platform windows` on Windows and choose a fresh output path. Existing files
are never overwritten. Templates use `${ASSET_ROOT}` until preparation resolves
paths to the selected asset directory. Device IDs, PipeWire restore tokens,
project text and credentials are never exported from a personal collection.

The portable template uses a 1920×1080 canvas. OBS output/encoder settings belong
to its profile and are configured separately. Comparison A/B uses the two halves
of one display capture; select it through the controller to calibrate the split
to the selected display's actual dimensions. Privacy hides video only: audio
remains under the explicit mute controls.

Background blur is optional. Install the appropriate platform release of
[obs-backgroundremoval](https://github.com/royshil/obs-backgroundremoval) if you
want it; no plugin binary or model is bundled. Missing optional effects/devices
leave core scene and recording controls available.

## Post-production on Windows

Open a finished video in **Subtitles**, select **Italian** and the microphone track, and choose **Argos** or **Ollama**. The job writes the original SRT and one SRT per selected translation language. Enable **Generate English audio** to include English and export an additional `.dub.en.m4a` file. The optional MKV includes the original audio and the English dub. Both files are written beside the source video.

Choose a voice profile before selecting **Download and install**. On Windows x64, Studio Controls prepares the selected speech and translation components, FFmpeg with FFprobe, and the voice runtime in the user's Studio Controls data folder.

| Profile | Downloads and requirements |
| --- | --- |
| Piper | Private Python, Piper and a 63 MB English voice. Runs on CPU. |
| Kokoro | Private Python and Kokoro ONNX Runtime with about 354 MB of voice data. Runs on CPU. |
| Qwen3-TTS | Private Python, PyTorch CUDA 12.8 and the 1.7B Base model. Requires a compatible NVIDIA driver and several GB of storage. Choose a clean 3–30 second voice sample. The optional exact transcript improves voice matching. |
| Existing Piper tools | Point Studio Controls at Python with Piper already available and an English ONNX voice with its matching `.onnx.json`. |

The models download during setup. Recognition, local translation and dubbing then run on this PC. Use ranges such as `0-35,255-287` to preserve original audio in the opening and closing. Put boundaries between subtitle cues. The dub uses the chosen original track within those ranges. Outside them, it contains the synthesized voice and silence.

To dub a reviewed English SRT without reopening Studio Controls, run:

```text
python Shared/scripts/DubRecording.py --media demo.mp4 --srt demo.en.srt --voice en_US-lessac-medium.onnx --keep-original 0-35,255-287 --mux
```

In YouTube Studio, open **Languages** for the video and add the English M4A as a dub if the channel has access to multi-language audio. See [YouTube Help](https://support.google.com/youtube/answer/13338784).

## Checks

All automated checks use project files, fake transports and synthetic data.
They never query real cameras, capture the screen, contact a live OBS instance
or overwrite an installed scene collection.

```sh
dotnet run --project Shared/StudioControls.Core.Tests -c Release --artifacts-path /tmp/studio-core-checks
cd Linux
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -v
python3 tests/run_gui_smoke.py
```

The Linux GUI smoke uses a private X display/home/D-Bus with fake devices.
Windows CI builds/publishes WinUI and runs its synthetic verifier. Build and
fixture checks do not establish real-device compatibility or measure capture,
encoding, CPU or GPU performance.

## Source layout and licensing

`Linux/` holds the GTK implementation and regressions; `Shared/` the .NET
protocol/models/service and fake-only checks; `Windows/` native integration;
`Scenes/` sanitized import templates; `Assets/` generic defaults and media;
`scripts/` project-specific setup/build commands.

Original code/artwork/cue: MIT, © 2026 Umberto Giacobbi. Third-party assets retain
their licenses. Keep the CRT footage attribution in the overlay and package;
see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

> - **File name** `README.md`
> - **Full path** `E:\vibekit\Apps\StudioControls\README.md`
> - **Path relative to the VibeKit repository root** `Apps/StudioControls/README.md`
