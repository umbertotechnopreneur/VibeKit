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
- For public Windows releases, deliver an unsigned `.msi` as the only distribution package. Sign local Windows development builds with the [shared VibeWare development certificate](../docs/windows-development-signing.md) for `CN=Umberto Giacobbi`. Reuse the registered signing key from the Desktop kit.

> - **File name** `AGENTS.md`
> - **Full path** `E:\vibekit\Widgets\AGENTS.md`
> - **Path relative to the VibeKit repository root** `Widgets/AGENTS.md`
