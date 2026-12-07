> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`

# Widget packaging

- Build distributions from the current widget source.
- For Debian and supported Debian-based Linux distributions, deliver a `.deb` package.
- For Windows widgets outside Nostalgia, publish Release builds as a portable ZIP and an unsigned MSI for both x64 and ARM64. Verify the architecture of the binaries and the installer before distribution. Both formats require the external .NET 10 runtime for that architecture. WinUI widgets use .NET Runtime, and Vignette (WPF/Windows Forms) uses Windows Desktop Runtime.
- Sign local Windows development builds with the shared VibeWare development certificate; keep public packages unsigned.
- Nostalgia uses its family build scripts and currently provides Windows x64 MSI packages.

> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`
