> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Widgets\Nostalgia\README.md`<br>
> **Path relative to the VibeKit repository root** `Widgets/Nostalgia/README.md`

# Nostalgia desktop effects

Water Ripple, Vignette, Retro Terminal, CRT Degauss and Retro Sound are packaged together and separately for Windows and Debian-based Linux. Each effect owns its settings, engine, icon and release version.

## Download the full suite

**Nostalgia** installs the launcher and all five effects in one step. Each effect also has its own entry in the application menu.

Each Windows and Debian beta build expires 14 days after it is built. The launcher and effects check the deadline at startup and while running. When a build expires, download a newer installer to continue. [Nostalgia releases](https://github.com/umbertotechnopreneur/VibeKit/releases?q=nostalgia)

| Platform | Package to choose | Requirements |
| --- | --- | --- |
| Windows 11 x64 | `Nostalgia-<version>-windows-x64.msi` | Microsoft .NET Desktop Runtime 10 x64 |
| Debian-based Linux with GNOME Shell 50 | `vibeware-nostalgia_<version>_<architecture>.deb` | Install with APT to resolve the native GTK and GNOME dependencies |

Windows packages are framework-dependent. A compatible .NET 10 runtime lets you use the MSI immediately. Install the runtime separately if needed. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

## Download just one effect

Choose the row for the effect you want. Windows builds provide a direct MSI for each effect and Debian builds provide a direct `.deb`.

| Effect | Windows x64 MSI | Debian package |
| --- | --- | --- |
| Water Ripple | `WaterRipple-<version>-windows-x64.msi` | `vibeware-ripple_<version>_all.deb` |
| Vignette | `Vignette-<version>-windows-x64.msi` | `vibeware-vignette_<version>_all.deb` |
| Retro Terminal | `RetroTerminal-<version>-windows-x64.msi` | `vibeware-retro-terminal_<version>_all.deb` |
| CRT Degauss | `CrtDegauss-<version>-windows-x64.msi` | `vibeware-crt-degauss_<version>_all.deb` |
| Retro Sound | `RetroSound-<version>-windows-x64.msi` | `vibeware-retro-sound_<version>_<architecture>.deb` |

Vignette uses the .NET Desktop Runtime 10 x64. The other four individual Windows packages use the .NET Runtime 10 x64. Use the suite or the individual packages on a given installation. Uninstall the earlier package variant before switching.

| Location | Responsibility |
| --- | --- |
| [Launcher](Launcher/) | Windows and Debian launchers for the suite. |
| [Shared/Windows](Shared/Windows/) | WinUI 3 library for the studio layout, About, close dialog, tray presentation and display selection. |
| [Shared/Native](Shared/Native/) | Windows bridge between the CRT Degauss and Retro Sound WinUI studios and their C++ engines. |
| [Shared/Linux](Shared/Linux/) | GNOME Shell integration and Linux preferences components. Retro Sound has its own Python/GTK process. |
| [Shared/Assets](Shared/Assets/) | VibeWare artwork and its license notice. Product-specific icons, recordings and shaders live with the effect. |
| [build](build/) | Package entry points and staging conventions. |

## Build from source

Build each distribution on its native operating system: build Windows packages on Windows and Linux packages on Linux. Do not use virtual machines for Nostalgia builds.

Run these commands from this directory. Windows requires the .NET 10 SDK, WinUI build tools, MSVC x64, the Windows SDK, Python and WiX 5.0.2. The local channel signs the executable and MSI with the registered VibeWare development certificate. Use `-Channel public` to produce the unsigned Windows distribution.

```powershell
.\build\Build-Windows.ps1 -Widget CrtDegauss -WixPath <path-to-wix.exe>
```

Replace `CrtDegauss` with any product directory name. The default destination for this example is `artifacts/packages/local/windows/x64/CrtDegauss/`.

To build the five individual MSI files and the suite MSI in one run:

```powershell
.\build\Build-Windows.ps1 -Widget All -WixPath <path-to-wix.exe>
```

The suite uses the x64 .NET Desktop Runtime 10 because Vignette requires it. The MSI installs the **Nostalgia** launcher and five individual effects in the Start menu and has one uninstall entry, **Nostalgia**. Uninstall the individual effects before installing the suite. To return to individual packages, uninstall the suite first.

The launcher switches each effect on or off and opens its full control panel from the row menu. Opening a closed panel leaves its effect off. The window follows the Windows theme and animation preference.

On Windows, the launcher remembers each confirmed switch change for the current user. Select **Avvia il launcher con Windows** at the bottom of the launcher to restore those choices at sign-in. When you select it, the launcher records the current state of effects that have no saved choice yet. At the next Windows sign-in, it starts the saved enabled effects in the background and leaves closed, disabled effects off. Opening the launcher from the Start menu shows the live state.

Each effect also has its own sign-in option in the row menu. The menu displays **Avvio con Windows gestito dal launcher** when the suite controls that effect at sign-in. Turning off the launcher's sign-in option returns control to each effect's individual startup setting.

On Windows, a switch sends its command directly to the effect over a named pipe scoped to the current user and session. Enabling a closed effect starts its process in the background. Disabling a closed effect completes immediately. The launcher allows 20 seconds from the click for startup and confirmation, and shows a progress dialog for slower changes. If the reply is lost, the launcher reads the effect's state before updating the switch.

Run the Windows switch and sign-in regression checks with `dotnet run --project Launcher/tests/EffectSwitchChecks.csproj -c Release -p:Platform=x64`. They use private test pipes and a temporary user registry key.

On a Debian build host, invoke the product's Linux builder. The four GNOME extensions use Debian architecture `all`. Retro Sound compiles its mixer for the host architecture. The builders require the Debian packaging tools and the dependencies declared by each product.

```sh
python3 RetroSound/Linux/build-package.py
```

To build the five individual Debian packages and the complete suite with its GTK launcher:

```sh
python3 build/build-linux.py
```

For example, on amd64 install the suite with:

```sh
sudo apt install ./artifacts/packages/local/linux/amd64/Nostalgia/vibeware-nostalgia_1.0.11_amd64.deb
```

APT resolves the operating-system dependencies, including GNOME Shell 50. Open **Nostalgia** from the GNOME application menu to switch effects on or off, open their independent panels, and choose whether the launcher starts at sign-in. GNOME manages the extensions in the current session. Water Ripple and Retro Sound keep their existing sign-in controls in their own panels.

All builders accept `NOSTALGIA_ARTIFACTS` to change the artifact root and `NOSTALGIA_CHANNEL` to select `local` or `public`. Override just the final destination with `-OutputDirectory` on Windows or `--output-dir` on Linux. Keep payloads separate per effect: the native Windows engines use the same DLL filename.

| Under `artifacts/` | Contents |
| --- | --- |
| `packages/<channel>/<os>/<arch>/<product>/` | Completed packages. The filename identifies the product and package version. |
| `work/` | Project-specific compiler, restore and native build intermediates. |
| `stage/` | Private packaging runs. A completed installer replaces its destination only after packaging and any required signing succeed. |

## Add an effect

Create a sibling product directory. On Windows, reference [Nostalgia.WinUI](Shared/Windows/Nostalgia.WinUI.csproj), supply the product identity and current icon, and connect the shared close choices to the engine's quit and tray actions. Add one [Windows catalog entry](build/windows-products.json) for the project, installer identity, runtime and artwork. Both the compiler entry point and the MSI generator read it. On Linux, supply the appropriate GNOME extension or GTK application and use the [Linux package workspace](build/linux_package.py). Register the product and any shared-source dependencies in the [CI selector](../../scripts/ci/select_projects.py).

Runtime coordination is a separate interface from UI sharing. Windows effects participate once per process using the [public desktop-effects contract](../Shared/desktop-effects-contract.md). The Linux extensions share shell-session modules; Retro Sound manages its audio device and process separately.

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Widgets\Nostalgia\README.md`<br>
> **Path relative to the VibeKit repository root** `Widgets/Nostalgia/README.md`
