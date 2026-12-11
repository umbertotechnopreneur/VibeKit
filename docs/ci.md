# CI and releases

GitHub discovers workflows in the root `.github/workflows/` directory. The copies inside applications document their original configuration; they do not execute.

[Guida alle release in italiano](release-it.md)

Windows packages for development previews and stable releases use the Release configuration. Each Windows application produces portable ZIPs and MSIs for x64 and ARM64. Managed Windows packages require an external .NET 10 runtime of the same architecture. Vignette requires the .NET Desktop Runtime for WPF. The publisher checks managed Windows ZIPs for the expected runtime configuration and rejects bundled .NET runtime binaries. HelpMe keeps its Windows packages in signed-in Actions downloads. Public GitHub release assets exclude MSIX packages. Ghostty Shaders supports Linux only.

## Selective CI

`monorepo.yml` starts on pushes to `main` and pull requests targeting `main` when they include a change outside the documentation filters. Markdown, MDX, reStructuredText and AsciiDoc files, plus images and PDFs under `docs/`, do not start CI by themselves. HelpMe's CodeQL and dependency review use the same exclusions for their automatic push and pull request triggers. Mixed code and documentation changes still run CI; manually started and scheduled workflows remain available. GitHub evaluates path filters on a limited change list, so unusually large changes may need a manual run.

When started, `monorepo.yml` compares every commit in a push, or the pull request's merge base and head. Deleted and renamed files participate in selection. The coordinator fails with a diagnostic if the Git comparison base cannot be resolved. Project selection uses Git directly.

| Directory | Pipeline |
| --- | --- |
| `Apps/HelpMe/` | Quality, Windows/Linux build and tests, Debian packages |
| `Apps/RepoRadar/` | Offline integration checks, Windows x64 and ARM64 MSIs and portable ZIPs, Debian amd64 package |
| `Apps/MarkVibe/` | Quick checks on Windows and Linux |
| `Apps/ThermalRight Panel/` | Windows builds and packages, Linux UI checks and Debian package |
| `Apps/UlanziDeck/` | Rust tests, builds and packages for the existing target matrix |
| `Apps/VoiceDucker/` | Windows x64 and ARM64 MSIs and portable ZIPs, regression checks and archive verification |
| `Apps/WorkTrail/` | Windows x64/ARM64 compilation and PowerShell packaging safeguards; optional manual lint/tests |
| `Apps/Ghostty Shaders/` | Manager checks with isolated configuration directories |
| `Widgets/OpenAI/` | Shared .NET calculations on Windows/Linux and synthetic watchdog ownership checks |
| `Widgets/Nostalgia/` | One consolidated Windows job and one Linux job. Changed effects retain their model/native/GTK checks; each platform publishes one suite installer. |
| `Apps/StudioControls/` | Shared synthetic checks, isolated GTK/WinUI startup and Windows ZIP/Linux Debian packages |

A mixed change selects only the projects whose code or build inputs changed. For example, editing the HelpMe README and the MarkVibe packaging script selects only MarkVibe. The paths and consumers of shared files are listed in `scripts/ci/projects.json`. An unclassified shared build input stops selection until its consumers are recorded in the catalog or the selector identifies it as a non-build input. Changes limited to the release command and its catalog run the coordinator's tests without rebuilding applications.

Development takes place on `dev`. A promotion PR to `main` runs the selected checks. After merging a PR from a branch in this repository, the push dispatcher can reuse a successful PR result when the previous `main` commit and the tested checkout tree both match. It runs the normal checks for direct pushes, different trees, unavailable results or a PR whose checks have yet to finish. Reuse applies to the monorepo checks only; release artifacts have a separate provenance check.

A Nostalgia-only PR uses four runners: project selection, consolidated Linux checks/packages, consolidated Windows checks/packages and the required result. The consolidated build produces one Windows MSI and one Debian package. The individual effects are components of the suite. CI routing and validation code is checked by the coordinator's regression tests; changing that code alone does not rebuild unrelated applications. Changed workflow definitions also run actionlint in that coordinator job. An edit limited to artifact expiry in a reusable CI workflow runs workflow lint without rebuilding its packages.

The Nostalgia beta tag publisher reuses the two package artifacts from the successful PR when the repository, merged same-repository PR, previous `main` base and tested Git tree match. Both nonempty artifacts must still be available and less than 24 hours old. The publisher checks the tag and suite package versions before uploading. Missing, expired, stale or unverifiable artifacts trigger one fresh consolidated build per platform. This avoids recompiling at the tag while retaining the beta's 14-day expiry from its original compilation.

OpenAI Usage checks use synthetic account data and isolated temporary storage. They do not contact the owner's Codex account or claim native WinUI/GTK validation. Ripple also checks the portable C# model and the recovery policy; its checks run independently of release publication. Adding a project requires a catalog entry in `scripts/ci/projects.json`, a reusable workflow, and the corresponding dispatcher and result jobs.

When CI runs, **VibeKit CI required** requires successful selection and every selected reusable workflow, and accepts skips only for unrelated applications. Do not make this or another path-filtered workflow a mandatory branch protection check: GitHub leaves skipped required checks pending and blocks documentation-only pull requests. HelpMe CodeQL and dependency review retain separate scoped triggers; the existing CodeQL schedule is preserved. They require the corresponding GitHub repository features. On private repositories, set `CODE_SECURITY_ENABLED=true` only after enabling GitHub Code Security. Otherwise, dependency checks use NuGet audit for direct and transitive high/critical vulnerabilities (including audit-source errors), and CodeQL reports that analysis is unavailable. NuGet audit does not replace dependency-diff or license review.

Use **Actions → VibeKit CI → Run workflow** to select one project or all configured projects. Individual application workflows also retain manual entry points. Normal commits build CI artifacts. Releases and Microsoft Store submissions use their own entry points.

Most CI package artifacts expire after seven days, and MarkVibe check logs and StudioControls screenshot previews expire after two days. The nightly cleanup can remove older or failed CI artifacts sooner while preserving the latest two successful runs per artifact name within that expiry window. It defers when another workflow is active and preserves artifacts produced by releases, tag pushes and Store packaging.

WorkTrail ordinary CI compiles Windows x64 and ARM64 with the existing dependency checks and analyzers. Its lint and regression suites are opt-in through `run_tests` on the manual WorkTrail workflow; the known platform-dependent Samoa test remains visible there and is not part of the ordinary build gate.

## Application paths

Each build job runs in its application directory. Setup actions, artifact upload/download paths, and workspace-root environment paths are explicitly prefixed, since `defaults.run.working-directory` only affects shell steps. WorkTrail source-header enumeration and folder formatting are restricted to its application directory. Its standalone staged-formatting hook still requires a Git-root fixture and is not installed as a monorepo hook. Application scripts remain self-contained.

## Versions and release workflows

Versions belong to applications. Tags use an application prefix:

| Application | Tag example | Root entry point |
| --- | --- | --- |
| HelpMe | `helpme/v1.2.3` | `helpme-release.yml` |
| WorkTrail | `worktrail/v1.2.3` | `worktrail-release.yml` |
| VoiceDucker | `voiceducker/v0.2.0-stable` | `voiceducker-release.yml`, manual |
| UlanziDeck | `ulanzideck/v0.4.0-stable` | `ulanzideck-release.yml`, manual |
| MarkVibe | `markvibe/v0.1.0.2` | Reserved namespace; `markvibe-package-windows.yml` produces manual artifacts |
| Thermalright | `thermalright/v0.1.24` | Reserved namespace; CI produces artifacts without a release-publishing workflow |
| Studio Controls | `studio-controls/v0.3.0` | `studio-controls-release.yml`, tag or manual preview release |

Only HelpMe and WorkTrail retain automatic tag-triggered release preparation, scoped to their prefixes. Existing draft defaults, version checks, target architectures and packaging policies remain in effect. VoiceDucker publication is isolated in a manual workflow so its write permission is never required by reusable CI. UlanziDeck's Git tag prefix is removed from archive filenames, preserving the executable/package naming contract. Migrate its previous stable release to preserve release history before preparing a new version. If no published stable `ulanzideck/v*` release exists, the manual workflow can instead create an initial namespaced release: explicitly supply a new tag matching the checked-out `Cargo.toml` version. It will not choose an initial tag automatically. Once a stable release exists, the next-minor-version check applies as before. Existing tags are always rejected, and releases remain drafts by default. Never use the repository-wide `/releases/latest` to determine an application's latest release.

HelpMe's Store workflow remains an explicit manual action. Migrating a workflow does not validate, sign, install or publish a package.

## Publishing the consolidation

Local preparation does not update GitHub visibility, release assets, secrets, branch protection, or the live website. Before retiring the original repositories:

1. Publish the history-preserving `main` import and adapted workflows, then inspect actual CI results. Keep the application-specific licensing and attribution.
2. Complete the content/history review before making VibeKit public. Secret scanning supplements review; it does not certify that every document or image is suitable for publication.
3. Copy existing public releases into namespaced VibeKit releases with their original assets, notes and checksums. Preserve source attribution: historical standalone tags identify the original source commits, not a rebuilt monorepo revision. Do not execute downloaded assets or silently replace them with new builds. Scope latest-release lookup by application prefix.
4. Validate the public source, license, privacy and release links anonymously. Deploy the prepared website source changes after these destinations exist.
5. Make only the imported standalone application repositories private, then archive them. Keep VibeKit active. Cody/Luna Shell, VibeWare branding, Tools' remaining shell utilities, and other projects outside this import retain their own repositories.

The original local checkouts are separate backups. Archiving a repository on GitHub is a distinct action; the presence of a local archive folder does not change its online visibility or read-only state.

## Studio Controls

`studio-controls` selects `Apps/StudioControls/` and its reusable workflow.
It runs dependency-free .NET protocol/state checks on Linux and Windows, Linux
Python/GTK checks on a private display with fake devices, and a Windows WinUI
publish followed by synthetic DPAPI/card-rendering verification and isolated
window startup/theme checks. These checks never enumerate cameras, capture
media or connect to a live OBS instance. CI builds Windows x64 and ARM64 installers and portable ZIPs, plus an
architecture-independent Debian package, checks package contents/exclusions and
retains them as artifacts. It does not install packages or modify an OBS collection.
Interactive device compatibility remains a separate check on both platforms.

The application-scoped `studio-controls/v<version>` tag (or explicit manual
release action) runs all Studio Controls checks before publishing new preview
assets and SHA-256 checksums. Both platform versions must match the tag. Existing
release assets are never replaced, and the release does not become the monorepo's
latest release. The normal CI workflow retains read-only repository permissions;
only the final release job can write release metadata. Manual releases default to
drafts. Website downloads use an explicit application/version URL.
