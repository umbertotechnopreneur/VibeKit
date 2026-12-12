> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`

# Widget packaging

## Virtual machines, verification, and bulk reads

- Before starting, opening, connecting to, or using any virtual machine on Umberto Giacobbi's computer, tell him which VM and why, ask for permission, and wait for his explicit approval. This includes Windows Sandbox.
- Follow the [VibeKit verification rules](../AGENTS.md#virtual-machines-verification-and-bulk-reads). Run checks and tests only when Umberto explicitly requests them. Only compare installed files with build output if he specifically asks for that comparison.
- Tell Umberto before reading ten or more files in a task. Count files across all reads and batches. If the scope grows during the task, notify him before reading the tenth file.

- Build distributions from the current widget source.
- For Debian and supported Debian-based Linux distributions, deliver a `.deb` package.
- For Windows widgets outside Nostalgia, publish Release builds as a portable ZIP and an unsigned MSI for both x64 and ARM64. Verify the architecture of the binaries and the installer before distribution. Both formats require the external .NET 10 runtime for that architecture. WinUI widgets use .NET Runtime, and Vignette (WPF/Windows Forms) uses Windows Desktop Runtime.
- Sign local Windows development builds with the shared VibeWare development certificate; keep public packages unsigned.
- Nostalgia uses its family build scripts and currently provides Windows x64 MSI packages.

> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`
