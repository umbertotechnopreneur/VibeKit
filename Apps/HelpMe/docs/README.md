# HelpMe documentation

To try `hm` for the first time, start with the [README](../README.md#get-started).

## Using `hm`

| I want to… | Read |
| --- | --- |
| Find a command or see an example | [CLI reference](CLI_REFERENCE.md) |
| Change the model, chat limits, or other settings | [Settings](CLI_REFERENCE.md#change-the-model-or-conversation-limits) |
| Pick terminal colors or make my own theme | [Terminal themes](TERMINAL_THEMES.md) |
| Save useful notes or understand the token counters | [Memory, context, and costs](OPENAI_COSTS_AND_CACHING.md) |
| Use opt-in skills, Dream, and memory maintenance | [Skills and memory](SKILLS_AND_MEMORY.md) |
| Check what is saved locally and what is sent to OpenAI | [Privacy](PRIVACY.md) |
| Get help or report a problem | [Support](../SUPPORT.md) |

The [printable manual](PromptMeUp-CLI-Manual.pdf) is an older edition under the previous product name. The guides above include the newer saved notes, usage counters, and Settings screen.

## Working on HelpMe

- [Contributing](../CONTRIBUTING.md) covers the local build and contribution process.
- [Architecture](ARCHITECTURE.md) explains where the code lives and how questions, data, and command approvals move through it.
- [Build and packaging commands](../scripts/README.md) covers local development, Linux Debian packages, Windows MSI, Store packaging, CI, release drafts, and artifact cleanup.

## Platforms

I target Windows and Linux on x64 and ARM64. The MSI installs HelpMe for the current user on Windows 11 x64. The Store workflow uses MSIX for Windows x64 and ARM64. Linux packaging uses Debian packages. macOS is not supported because I do not have a Mac to develop and test it. Contributors willing to maintain macOS support are welcome. Linux compatibility depends on the distribution and its native libraries. I do not provide commercial Linux support.

Use [`document.template.md`](../document.template.md) for public technical documentation. Keep future product proposals in the owner's private MeUp notes.
