> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Widgets\Nostalgia\README.md`<br>
> **Path relative to the VibeKit repository root** `Widgets/Nostalgia/README.md`

# Nostalgia desktop effects

Download the current packages from [Nostalgia releases](https://github.com/umbertotechnopreneur/VibeKit/releases?q=nostalgia).

| Platform | Suite package | Requirements |
| --- | --- | --- |
| Windows 11 x64 | `Nostalgia-<version>-windows-x64.msi` | Microsoft .NET Desktop Runtime 10 x64 |
| Debian-based Linux with GNOME Shell 50 | `vibeware-nostalgia_<version>_amd64.deb` | Install with APT to resolve the GTK and GNOME dependencies |

Windows packages are framework-dependent. If you have a compatible .NET 10 Desktop Runtime x64 installed, use the MSI immediately. Otherwise, install the runtime separately from [Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

Nostalgia beta builds expire 14 days after compilation. Download a newer beta when the app shows the expiration message.

## Windows

Open **Nostalgia** from Start or the notification area. The launcher controls Water Ripple, Vignette, Retro Terminal, CRT Degauss, and Retro Sound. Use each row’s switch to control its effect, or open its panel from the row menu to adjust its settings. Opening a panel leaves the effect in its current state.

Closing a panel hides it. Closing Nostalgia leaves it in the notification area. Choose **Esci** from the notification-area menu to stop all effects and close the app. The launcher remembers changes confirmed through its switches and notification-area menu. Open **Impostazioni** to choose a theme and Acrylic background for every window. **Prestazioni** contains the automatic recovery switch and shared minimum delay for Water Ripple, Vignette, and Retro Terminal. Recovery also requires 30 seconds of stability. The shared frame limits apply to Water Ripple and Retro Terminal. In the same dialog, enable **Avvia Nostalgia con Windows** to restore selected effects in the background at the next sign-in.

Use a clean installation when coming from the older standalone Windows packages. Uninstall those packages before installing the new suite.

```mermaid
flowchart TD
    User["Start menu and notification area"] --> Launcher
    subgraph App["Nostalgia.exe · one WinUI dispatcher"]
        Launcher["Launcher · effect state and sign-in preferences"]
        Launcher -->|"Open or enable on demand"| Panels["Five effect modules · each owns its panel and settings"]
        Panels -->|"Render or play audio"| Engines["Graphics and audio engines"]
    end
```

### Build the Windows MSI

Build on Windows with the .NET 10 SDK, WinUI build tools, MSVC x64, the Windows SDK, Python and WiX 5.0.2.

```powershell
.\build\Build-Windows.ps1 -WixPath <path-to-wix.exe>
```

The result goes to `artifacts/packages/local/windows/x64/Nostalgia/`. The local channel signs the app and MSI with the registered VibeWare development certificate. Use `-Channel public` for an unsigned distribution. Use `-Offline` to build using the packages already available in the local NuGet cache.

The [Windows launcher project](Launcher/Windows/NostalgiaLauncher.csproj) publishes the five modules as libraries in one layout. Each native engine has its own DLL name. The launcher creates effect panels on demand and calls the modules directly on the UI dispatcher.

## Debian

The suite installer includes one launcher and four GNOME effects. Retro Sound has a separate GTK application and source build on Linux.

Run on the Debian build host.

```sh
python3 build/build-linux.py
```

Open **Nostalgia** from GNOME to switch effects, open panels and control sign-in behavior.

## Artifacts

Set `NOSTALGIA_ARTIFACTS` to override the artifact root or `NOSTALGIA_CHANNEL` to select `local` or `public`. Use `-OutputDirectory` on Windows or `--output-dir` on Linux to change the package destination.

| Under `artifacts/` | Contents |
| --- | --- |
| `packages/<channel>/<os>/<arch>/<product>/` | Completed packages |
| `work/` | Compiler, restore and native build intermediates |
| `stage/` | Private packaging runs |

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Widgets\Nostalgia\README.md`<br>
> **Path relative to the VibeKit repository root** `Widgets/Nostalgia/README.md`
