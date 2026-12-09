> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`

# Widget packaging

## Virtual machines, test runs, and bulk reads

- Before starting, opening, connecting to, or using any virtual machine on Umberto Giacobbi's computer, tell him which VM and why, ask for permission, and wait for his explicit approval. This includes Windows Sandbox.
- Tell Umberto before starting any test or test suite, including tests triggered by scripts or CI. Say what will run and where. Follow any additional approval requirements in this repository.
- Tell Umberto before reading ten or more files in a task. Count files across all reads and batches. If the scope grows during the task, notify him before reading the tenth file.

- Build distributions from the current widget source.
- For Debian and supported Debian-based Linux distributions, deliver a `.deb` package.
- For Windows widgets outside Nostalgia, publish Release builds as a portable ZIP and an unsigned MSI for both x64 and ARM64. Verify the architecture of the binaries and the installer before distribution. Both formats require the external .NET 10 runtime for that architecture. WinUI widgets use .NET Runtime, and Vignette (WPF/Windows Forms) uses Windows Desktop Runtime.
- Sign local Windows development builds with the shared VibeWare development certificate; keep public packages unsigned.
- Nostalgia uses its family build scripts and currently provides Windows x64 MSI packages.

> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`
