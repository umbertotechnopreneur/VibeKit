> **File name** windows-development-signing.md<br>
> **Full path** `E:\vibekit\docs\windows-development-signing.md`<br>
> **Path relative to the VibeKit repository root** `docs/windows-development-signing.md`

# Shared Windows development signing

Use one VibeWare development certificate with subject `CN=Umberto Giacobbi`
for local Windows packages. Every MSIX keeps its own package name and uses the
certificate subject as its development publisher.

On another Windows PC, copy the entire **VibeWare Development Signing** folder
from the Desktop. Under the Windows account that builds the applications,
open `Import-VibeWareDevelopmentSigning.cmd`. The launcher keeps the console
open so you can read the result. You can also run
`./Import-VibeWareDevelopmentSigning.ps1` from PowerShell in the copied folder.

The console checks the kit files, opens the PFX, and compares its thumbprint
with the public certificate. It then installs or reuses the private key in
`CurrentUser\My`, installs the per-user signing tools, and registers the
thumbprint. Windows prompts once for administrator approval to trust the public
certificate in `LocalMachine\TrustedPeople`. The final lines report signing
and MSIX trust separately. The setup output includes the public thumbprint and
expiration date and keeps the passphrase out of the console.

Run the same import again after a canceled trust prompt. The private key and
signing configuration are reused. Use `-SkipTrust` for a signing-only setup.

```mermaid
flowchart LR
    Kit["Portable backup<br/>PFX plus passphrase and public CER"]
    Personal["CurrentUser/My<br/>Windows account owns the signing key"]
    Trust["LocalMachine/TrustedPeople<br/>Windows trusts the public certificate"]
    Build["Local packaging<br/>SignTool or MSBuild selects the registered thumbprint"]
    Windows["Windows installer<br/>Verifies the artifact signature"]
    Kit -->|Import the private key| Personal
    Kit -->|Trust the public CER once| Trust
    Personal -->|Sign with the registered key| Build
    Build -->|Signed EXE, MSI or MSIX| Windows
    Trust -->|Publisher trust| Windows
```

| Repository | Local packaging |
| --- | --- |
| Filo | Signs the WinUI and CLI executables before creating the ZIP and MSI. Signs the MSI after WiX builds it. |
| Ram Taskman | Signs the Windows executable before creating the ZIP and MSI. Signs the MSI after WiX builds it. |
| VibeKit apps | HelpMe and WorkTrail Debug MSIX, MarkVibe and VoiceDucker local MSIX, Windows portable binaries where provided, and UlanziDeck, RepoRadar and ThermalRight Panel MSIs. |
| VibeKit widgets | Local OpenAI Usage, RetroTerminal, Studio Controls, Vignette and WaterRipple Windows MSIs. |

MSIX Store packaging follows the product's Store identity and signing procedure.
Public CI compiles Windows release candidates on GitHub without a signing key.

## Windows GitHub release drafts

MarkVibe, ThermalRight Panel, UlanziDeck, VoiceDucker, WorkTrail and HelpMe use
the shared release command from the repository root. GitHub Actions builds the
candidate for the selected commit. On Windows, sign in to Certum SimplySign
Desktop and use the same account to run the command. The repository Actions
variable `WINDOWS_RELEASE_CERTIFICATE_THUMBPRINT` identifies the public
certificate. Its signing key stays with SimplySign.

```powershell
python scripts/release/release.py markvibe --channel stable --version 0.1.0.119 --run-id 50503365836
python scripts/release/release.py ulanzideck --channel stable --build
```

Use `--build` to request the matching Actions run when an existing candidate
is unavailable. Use `--run-id` to use an existing successful run, including on a
later retry. For MarkVibe choose a four-part version above the packaged source
version. For a local signing preview use `--prepare-only`.
For a development draft from a branch under review, use `--channel dev
--preview-branch <branch>` with a packaging workflow that supports that branch.

The command verifies the candidate digest and keeps the signed files under
`%LOCALAPPDATA%\VibeKit\signed-releases` for retries. Each MSI is signed as an installer.
Each portable ZIP contains the first-party executables with Authenticode
signatures. Signatures use an RFC 3161 timestamp. The new `SHA256SUMS.txt`
covers the files after signing. GitHub's stored digests must match before the
command returns the draft link. Publishing a draft remains a separate action
on GitHub.

HelpMe's Windows assets in the draft are for maintainer review. Its public
GitHub release distributes Linux DEBs. The commercial Windows edition follows
the Microsoft Store procedure. Use the Certum Open Source certificate for
eligible publicly available open-source packages.

The [shared signer](../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1)
selects the registered thumbprint from the current user's Windows settings.
The backup contains the PFX with its private key, the public CER and PEM, and
the passphrase. The projects require the imported key for signed MSIX builds.
Use each project's normal Windows packaging command after importing the kit.

> **File name** windows-development-signing.md<br>
> **Full path** `E:\vibekit\docs\windows-development-signing.md`<br>
> **Path relative to the VibeKit repository root** `docs/windows-development-signing.md`
