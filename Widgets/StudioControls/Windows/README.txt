STUDIO CONTROLS — WINDOWS 11 x64

File name: README.txt
Full path: E:\vibekit\Widgets\StudioControls\Windows\README.txt
Path relative to the VibeKit repository root: Widgets/StudioControls/Windows/README.txt

With Microsoft .NET Runtime 10.0 for Windows x64 already installed, run the MSI
and choose Studio Controls in Start. If you need the runtime, install the x64
.NET Runtime separately from https://dotnet.microsoft.com/en-us/download/dotnet/10.0
and run the MSI. Studio Controls includes WinUI, the scene template and assets.
Install OBS Studio separately.


FIRST USE
1. Open OBS and enable its WebSocket server with password authentication.
2. In Studio Controls, enter the local host/port/password and choose Connect.
3. Choose Prepare OBS scene collection. Import the NEW file through OBS's
   Scene Collection > Import menu. Existing collections are not overwritten.
4. In OBS, select your screen, webcam, hardware camera and audio devices in
   source Properties. The portable collection begins on Privacy, muted, with
   capture devices unassigned. Enable only the inputs you intend to use.
5. Use Project to prepare the introduction, credits and links. For
   native camera framing, explicitly refresh/select a camera and Open controls.
6. Open Workflow editor to arrange scenes and set their durations. Choose Library to
   select a project and workflow. Rehearse plays the sequence locally.

The controller never starts OBS, recording or a recording resume automatically.
Privacy hides video; audio stays under your explicit mute controls. Closing
the controller does not stop OBS. Check OBS itself if the connection is lost.

PREPARE A DEMO FOR CODEX
1. Choose the project and workflow in Workflow editor > Library. Click a step
   to edit its duration, speaker note, transition and on-screen captions.
   In Chapter, the audience sees this step's title and description. Comparison
   A/B shows this step's left and right captions. Reuse either scene for another
   step to show different text. Rehearse runs the timer locally. Play in OBS
   displays each step's artwork as it switches scenes.
2. In Project, choose Export demo. The JSON contains the current project
   cards, links, branding, audio settings, optional embedded logo, and the
   selected workflow with its time target and ordered steps. Give this file
   to Codex. Preserve the project, workflow and existing step IDs while editing
   the same demo. In workflow.steps, each cards object holds chapter,
   chapterDescription, compareA and compareB.
3. Choose Import and apply in Project, then select the edited JSON. Matching
   project and workflow IDs update the existing demo. Other workflows remain
   available in the library. With a compatible OBS collection connected,
   Studio Controls updates the artwork, branding and intro sound. Chapter and
   Comparison A/B initially show the first corresponding step's text.
4. If OBS is offline, the demo is available in the editor immediately.
   Connect OBS and choose Save project & apply to OBS when ready. Use the OBS
   scene collection prepared in FIRST USE for initial scene and device setup.
   Demo JSON files open in Studio Controls. OBS imports scene collection JSON.

POWERSHELL
The MSI installs the following executable. For a build from source, set
$studio to the executable in that build. These pipelines wait for the GUI
executable and expose its result in $LASTEXITCODE, including in an interactive
PowerShell window. Run them from the working folder for your demo.

    $studio = Join-Path $env:LOCALAPPDATA 'Programs\Studio Controls\StudioControls.Windows.exe'
    $demo = Join-Path $PWD 'ram-taskman.demo.json'
    & $studio --export-demo $demo 2>&1 | Out-Host
    $LASTEXITCODE

    & $studio --import-and-apply $demo 2>&1 | Out-Host
    $LASTEXITCODE

When Studio Controls is open, the command uses its current selection. Save
pending project edits before a command-line import. When the app is closed,
the command uses the saved selection and the local OBS WebSocket configuration.
An older running copy may need to be quit from the tray before these commands
can reach an updated build.

To check a file in a separate, offline library, choose an empty working
directory. This example creates the library there and exports it for comparison.

    $library = Join-Path $PWD 'demo-check'
    & $studio --import-and-apply $demo --data-dir $library 2>&1 | Out-Host
    $LASTEXITCODE
    $roundTrip = Join-Path $PWD 'ram-taskman.roundtrip.json'
    & $studio --export-demo $roundTrip --data-dir $library 2>&1 | Out-Host
    $LASTEXITCODE

Exit codes
    0  Export completed, or import completed and OBS confirmed the update.
    1  Command failed. Read the message for the file, selection or busy state.
    2  Imported locally. This is the expected import result with --data-dir.
    3  Imported locally, but the OBS update was incomplete. Check the scene
       collection and the connection, then apply the project again.

SUBTITLES FROM A SAVED RECORDING
1. In Subtitles, choose a local video or audio file, or use the last recording
   saved through Studio Controls. OBS can be closed while you transcribe.
2. Choose the spoken language and the audio track containing the microphone.
   Track numbers count audio streams in the saved file, starting at 1. Use SRT
   for a video editor or WebVTT for a web player.
3. Choose CPU, AMD or Intel GPU with Vulkan, or NVIDIA GPU with CUDA.
   Download and install prepares the selected speech engine, decoder and model
   for your user account. The GPU options require a compatible graphics driver.
   Existing tools lets you use your own model, whisper.cpp CLI or FFmpeg with
   its integrated Whisper filter.
4. For an English demo, keep English as the spoken language. Original SRT for
   Codex creates the English file to attach in chat. To translate on this PC,
   choose Argos Translate or Ollama and tick the output languages. Use Download
   and install once for those models. Ollama downloads can be several gigabytes.
5. Choose Generate subtitles. Open output folder takes you to the original
   and translated files beside the video. Each translation keeps the original
   cue times. Repeated runs get numbered filenames. Review names before publishing.

SETTINGS AND UPDATES
Preferences, DPAPI-protected passwords, generated cards and bounded diagnostics
are kept under the current user's LocalAppData\VibeKit\StudioControls folder.
Run the newer version of the MSI to update. The installer keeps preferences,
logs and generated project cards in the existing per-user location.
Your OBS recordings and existing scene collections remain managed by OBS.

VALIDATION
CI builds the native Windows application and can run synthetic artwork/settings
checks (--verify) and an isolated native UI/theme check (--ui-smoke). These modes
do not contact OBS, enumerate cameras or capture media. CI success is separate
from real-device compatibility: validate camera controls, monitor selection,
audio and a short recording manually on your Windows computer.

SUPPORT AND LICENSES
Source: https://github.com/umbertotechnopreneur/VibeKit
Website: https://umbertogiacobbi.biz/
Use Export diagnostics to create a ZIP excluding settings and credentials.
Keep LICENSE, THIRD-PARTY-NOTICES.md, Licenses/ and Assets/CREDITS.txt with the app.
The CRT footage attribution must remain visible in the Test card overlay.

File name: README.txt
Full path: E:\vibekit\Widgets\StudioControls\Windows\README.txt
Path relative to the VibeKit repository root: Widgets/StudioControls/Windows/README.txt
