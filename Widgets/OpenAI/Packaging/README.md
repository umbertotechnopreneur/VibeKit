> - **File name** `README.md`
> - **Full path** `E:\vibekit\Widgets\OpenAI\Packaging\README.md`
> - **Path relative to the VibeKit repository root** `Widgets/OpenAI/Packaging/README.md`

# OpenAI Usage packages

OpenAI Usage **0.4.35** ships as a Windows x64 MSI, a Windows x64 portable ZIP, and a Linux amd64 Debian package. [Download the release](https://github.com/umbertotechnopreneur/VibeKit/releases/tag/openai-usage%2Fv0.4.35)

## Windows

Open `OpenAIUsage-0.4.35-windows-x64-<build timestamp>.msi` to install for the current user, then launch **OpenAI Usage** from Start. The CI build appends its UTC timestamp to the MSI filename. For portable use, extract `OpenAIUsage-0.4.35-windows-x64-portable.zip` and run `OpenAIUsage.Windows.exe` from the extracted folder. Keep the other files alongside the executable.

Both formats include Windows App SDK components and require the shared **Microsoft .NET Runtime 10.0 (x64)**. If a compatible runtime is already installed, either package is ready to use. Otherwise, install the runtime separately. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

- The MSI installs in `%LOCALAPPDATA%\Programs\OpenAI Usage`.
- Uses the [VibeKit installer layout](../../../docs/installers/README.md) with native progress, Add/Remove Programs and major-upgrade handling.
- To install another MSI build with the same product version, uninstall the existing build first. MSI major upgrades require a newer version.
- Does not add autostart or a background service. It does not install or sign in to Codex.
- Private settings/history remain in `%LOCALAPPDATA%/OpenAIUsage` after uninstall.
- **OpenAI Usage · Preferences** is a flat native acrylic form in a window owned by the widget. It stays above its owner and is excluded from the taskbar and Alt+Tab; the form is rendered directly on the window surface.

## Linux amd64

On Ubuntu 24.04 or a compatible Debian-based distribution, run this command from the download directory.

```sh
sudo apt install ./openai-usage_0.4.35-1_amd64.deb
```

Launch **OpenAI Usage** from the application menu or run `openai-usage`.

- The package includes a source-built Linux backend under `/usr/lib/openai-usage` and declares the shared .NET 10 runtime as an APT dependency.
- APT resolves declared GTK 4.14+, libadwaita 1.5+, Python GI/Cairo and system-library dependencies from configured repositories.
- Install the Codex CLI separately from its official distribution and run `codex login` yourself.
- Remove with `sudo apt remove openai-usage`. Personal state under `~/.local/state/openai-usage` is preserved.
- Native Ubuntu installation/runtime testing has not been performed in this Windows environment.

## Rebuild

For Windows, from the project root in PowerShell:

```powershell
$imports = $null
foreach ($arch in 'x64', 'arm64') {
    $imports = & .\Packaging\Prepare-Packaging.ps1 -WindowsOnly -Architecture $arch -PreviousImports $imports
    & .\Packaging\Build-WindowsDistribution.ps1 -Imports $imports -Architecture $arch
}
```

The local build signs the executable and MSI with the shared VibeWare development certificate for `CN=Umberto Giacobbi` and writes the MSI to `artifacts/installers/local/windows-x64/`. Pass `-Channel public` to `Build-WindowsDistribution.ps1` to create the unsigned MSI and portable ZIP in `artifacts/installers/public/windows-x64/`. Both use the same source-built payload and dependency notices. Pass `-Architecture arm64` to build the corresponding ARM64 packages; the output uses `windows-arm64/`. The Windows builder checks the MSI requirements, verifies the ZIP contents when produced and removes its staging directory.

On Linux, `bash Packaging/Build-Debian.sh` writes the Debian package to `artifacts/installers/local/linux-amd64/`. To reproduce the CI output path, run `OPENAI_USAGE_CHANNEL=public bash Packaging/Build-Debian.sh`.

The combined Windows and Ubuntu packaging workflow uses these PowerShell commands.

```powershell
$imports = & .\Packaging\Prepare-Packaging.ps1
& .\Packaging\Build-Installers.ps1 -Imports $imports
```

Preparation downloads official NuGet runtime/tool imports and explicitly scans their archives and extracted files with Defender before use. It returns a verification object kept only in the current PowerShell execution. Pass it directly to the builder; never export it to disk. No scan report, antivirus history, hash inventory or persistent verification manifest is written.

The combined build verifies the prepared imports, rebuilds from source, checks the compiled application version, runs behavioral checks and validates the MSI and Debian package. Pass `-Channel public` to `Build-Installers.ps1` to also create the portable ZIP. Each build retains the latest package of each format in its channel and architecture directory.

To remove generated files, including the current release packages, run the cleanup script.

```powershell
& .\Packaging\Clean-BuildOutputs.ps1
```

Use `-WhatIf` to inspect that explicit cleanup first.

The WiX compiler is staged temporarily as version 5.0.2; no global compiler installation or WiX 7 license settings are modified. Windows installers use deterministic component identities and a stable upgrade code. Debian packages use the documented ar/ustar format and include file checksums, dependency metadata and Unix file modes.

> - **File name** `README.md`
> - **Full path** `E:\vibekit\Widgets\OpenAI\Packaging\README.md`
> - **Path relative to the VibeKit repository root** `Widgets/OpenAI/Packaging/README.md`
