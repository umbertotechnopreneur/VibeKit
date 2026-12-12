> **File name** `AGENTS.md`<br>
> **Full path** `E:\vibekit\AGENTS.md`<br>
> **Path relative to the VibeKit repository root** `AGENTS.md`

# VibeKit agent guidance

## Virtual machines, verification, and bulk reads

- Before starting, opening, connecting to, or using any virtual machine on Umberto Giacobbi's computer, tell him which VM and why, ask for permission, and wait for his explicit approval. This includes Windows Sandbox.
- Across VibeKit, run checks, tests, smoke tests, benchmarks and other validation only when Umberto explicitly requests them. Limit them to the requested scope. Editing, building, packaging, installing, committing or pushing does not authorize extra checks. Do not routinely ask whether to run them.
- Before running requested tests, tell Umberto what will run and where, including tests triggered by scripts or CI. Leave required branch protections in place. If delivery requires unrequested checks, explain the requirement and wait for his decision.
- For installations, report the installer result. Only compare installed files with build output, including file lists, sizes or hashes, when Umberto explicitly requests that comparison.
- Tell Umberto before reading ten or more files in a task. Count files across all reads and batches. If the scope grows during the task, notify him before reading the tenth file.

- Keep each application self-contained. Read its own `AGENTS.md` before changing it; project guidance may add more specific requirements.
- Keep shared, project-independent shell utilities in `scripts/`; put application-specific commands in the application's `scripts/` and documentation in its `docs/`.
- Preserve unrelated changes and never commit credentials, private data, local configuration, generated artifacts, or machine-specific paths.
- This Linux installation runs from a portable USB drive. Before configuring AI acceleration or storage, inspect the host's RAM, GPUs, and disks. Agree with the owner before placing data or caches on an internal host disk.
- Never log out, reboot, shut down, restart the desktop, or stop the graphical session. If a change requires a new login or reboot, leave the session running and tell the owner.
- Keep repository content in English and use the owner's preferred language in conversation. Follow applicable project licensing and attribution.
- macOS is not a supported platform for VibeKit applications: the owner has no Mac for development or testing. Do not add macOS build, test, release, or support claims; welcome contributors who want to maintain that platform.
- Build native applications using appropriate platform UI and integrations. Write maintainable, efficient code that respects memory, CPU, GPU, energy, and storage.
- When asked to measure performance or investigate bottlenecks, choose checks suited to the project and hardware. Where warranted, use resource limits and proactive safeguards, including temporary suspension and recovery after sustained stability. Keep thresholds and monitoring proportionate to the task.
- Give users control of automatic behavior. Respect manual and emergency stops, explain protective actions, and provide useful status or notifications. Never automatically resume after an error when recovery cannot be established as safe.
- Imported projects retain their existing histories and instructions. Their original CI workflows are reference material until explicitly adapted to the monorepo.

## Generated build output

- Build Windows applications on Windows and Linux applications on Linux; do not use virtual machines for builds.
- Put build and packaging output in each project's artifacts directory. A suite with a shared packager may use one artifacts directory with distinct product folders.
- Keep the latest useful local deliverable for each product, platform, architecture and distribution channel, including different package formats. Keep Debug output in a reusable location instead of accumulating dated build folders.
- Finish creating and validating a replacement before removing the prior deliverable in its scope. Preserve other channels and architectures, source files and user data. Remove disposable staging created by the current packaging run when it ends.

## Local Windows development signing

- Sign local Windows development builds with the [shared VibeWare development certificate](docs/windows-development-signing.md) for `CN=Umberto Giacobbi`. Reuse the imported Desktop kit and follow the established release signing rules.

> **File name** `AGENTS.md`<br>
> **Full path** `E:\vibekit\AGENTS.md`<br>
> **Path relative to the VibeKit repository root** `AGENTS.md`
