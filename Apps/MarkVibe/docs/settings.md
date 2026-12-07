> **File name** `settings.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\settings.md`<br>
> **Path relative to the MarkVibe application root** `docs/settings.md`

# Settings and workspace resumption

C# `Preferences` owns settings. The native WinUI dialog updates validated values
and the desktop model publishes renderer appearance snapshots. Settings are stored
in `desktop-settings.json` under `%LOCALAPPDATA%\MarkVibe\Windows`, or the
portable `data/` directory. WebView2 owns only its renderer profile.

Settings has three categories. Appearance groups the theme, graph palette,
fonts, Acrylic and language. Document groups reading, workspace and file
association settings. AI groups providers and connection tests. Appearance and
Document use two columns when there is room and a single scrolling column in a
narrow window. All three tabs use the same viewport at a given window size.
Save errors, Reset and Close stay outside the scrolling content.

The sidebar has two searches. Pages searches the Markdown contents of the
workspace, shows progress and keeps matching files in their folder hierarchy.
Outline searches the open document. Select an excerpt or use the previous and
next controls to move the highlight in the reader or source view.

| Setting | Purpose |
| --- | --- |
| Appearance and language | System, light/dark and available translations |
| UI font | Native application typeface |
| Graph font | Independent typeface for graph labels and cards |
| Document font | Reader and export typeface, with the active document theme as the default |
| Map colors | Ten graph palettes with light and dark variants |
| Acrylic map surfaces | Optional material for the graph, toolbar and inspector |
| Document presentation and themes | Technical, Editorial or Compact; independent light/dark document and code choices |
| Hyperlink underline and reading size | Reader/export link decoration and bounded reading scale |
| Recognize Markdown paths | Ctrl-click an inline-code path to open a Markdown document in the current workspace. Enabled by default. |
| Show source as plain text | Read and copy Markdown without syntax highlighting |
| Reopen the last document | Open the last workspace and document at the previous reading position |
| AI provider | Choose OpenAI API key, OpenRouter or Windows Codex CLI |

Folder reader choices can override the global document font and other reader
appearance settings without writing into the source folder. The font catalog
is `src/MarkVibe.Core/Presentation/ui-fonts.json`. Windows offers its installed
families, including supported Nerd Font Mono variants. Each font name appears
in its own typeface in the list and in the selected field.

The Markdown reader starts with **Ivory** paper, with a darker version for dark mode.
Choose **Paper** beside the zoom controls to preview ten textures in the
native gallery. **Apply paper** saves the choice for this workspace. Choose **Theme
background** for a plain reading surface. Contrast themes use the system
background for legibility.

WinUI uses the Windows accent for selections, menu icons and active resize handles.
The toolbar uses a light wash of that accent over a solid surface matched to
the current theme. The Pages and Outline sidebar and the entire status bar
expose one thin Windows desktop Acrylic backdrop. The reader has one 16 DIP
corner at the lower left. In Split view it follows the reader when the divider
moves. Monaco keeps square corners.
The native graph follows the shell's light or dark appearance and respects
system motion settings. Acrylic on the map is off by default and falls back
to solid fills when Windows disables transparency. The model sends document
and code themes to WebView2. Settings,
About and confirmation dialogs are native WinUI surfaces.

Windows reopens the remembered local workspace when permitted and accessible.
`--open` takes precedence. Disabling remembering clears local session metadata;
source files and map sidecars remain intact. Reset restores preference defaults.

The Markdown association action opens Windows Default apps. Effective status is
queried separately for `.md` and `.markdown`; portable/source copies cannot register
an installed handler. This action remains available after declining installation setup.

Both API-key fields mask the credential. **Test OpenAI key** sends a short
diagnostic prompt through Responses and saves the candidate after a completed
reply. **Verify OpenRouter key** checks the credential with OpenRouter and saves
it after the check succeeds. Codex Test uses a synthetic CLI request. The OpenAI
and Codex tests can consume account usage. All verification actions run
independently of the conversation and document. Opening the assistant can load
available models. [AI editing](ai-editing.md) · [Security](security.md)

The retired browser application's localStorage is not read, migrated or removed.

> **File name** `settings.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\settings.md`<br>
> **Path relative to the MarkVibe application root** `docs/settings.md`
