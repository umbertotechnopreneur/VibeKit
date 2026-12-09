> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\design\focus\README.md`<br>
> **Path relative to the MarkVibe application root** `docs/design/focus/README.md`

# Focus UI reference

Use this gallery as the implementation reference for MarkVibe. The designs extend
the Focus option selected by Umberto Giacobbi. OpenAI ImageGen generated the
mockups using sample content. The written dimensions, control behavior and
localized strings govern implementation where a mockup shows a visual variation.
[ImageGen prompt set](imagegen-prompts.md)

![Focus reading view with the floating zoom controls](02-leggi.png)

## Shell and navigation

- Keep the MarkVibe mark and native window controls in a short title bar. Center
  the four view labels `Leggi`, `Codice`, `Vista combinata` and `Mappa`.
- Start the viewer directly below the title bar. Keep the document outline in
  the left navigation panel and put the document's search in one compact panel
  opened by the rail magnifier or `Ctrl+F`. Include the query, match count,
  previous and next actions and selectable excerpts in that panel. Workspace
  search belongs to `Pagine` and searches across the open folder.
- Keep reader text proportional and centered. Use monospace for source and code.
  Show each named font in its own typeface in the font picker and selected row.
- Use a single footer row with the folder breadcrumb and `About…`. A breadcrumb
  segment opens its folder in MarkVibe. Its context menu can also open the folder
  in File Explorer. Keep `Terms`, `Privacy`, `VibeWare` and `Manifesto` in About.

## Floating viewer controls

| Property | Reference |
| --- | --- |
| Placement | Float the zoom control near the bottom inside the relevant viewer. Keep document, map and embedded diagram zoom scoped to their own viewport. |
| Actions | Zoom out, current percentage, zoom in, fit width and fit height. Use the measured content and available viewport for both fit directions. The main reader adds a button that cycles the centered column through Standard, Large and X-Large, followed by Paper, Reading appearance, Copy file path, Show in File Explorer and Open in terminal. |
| Material | Keep the scrolling document visible and blurred beneath the glass. Composite the toolbar in the same rendering surface as its content: use a backdrop filter inside WebView2 and in-app Acrylic over native map and comparison views. |
| Corner radius | 8 px in the visual reference. Use 8 DIP in XAML and 8 CSS px in WebView2. |
| Resting outline | 1 physical pixel where supported, at 50% opacity. Choose a theme-appropriate neutral stroke. |
| Hover outline | Increase to a 2 px stroke within the same bounds. |
| Elevation | Cast a soft visible shadow at rest and increase its depth on hover. Use native elevation or the corresponding WebView2 shadow. |
| Accessibility | Keep icon tooltips and localized automation names. Use solid legible surfaces in Windows contrast themes and respect reduced motion. |

Apply the same treatment to controls that float over Markdown, code, split
views, maps and inline previews, including Mermaid. Render a toolbar within the
surface it affects. Keep navigation drawers and settings rows quiet and flat.
Center each form as a single block, measuring from the widest visible caption
to the far edge of the fields. Right-align the labels with trailing colons
and left-align the fields and actions across a shared gap. Include connection
status, toggles and pickers. Stack captions above fields in narrow windows.
Use the same segmented selector for views, navigation and settings. Reserve
space for both label weights so selecting a tab keeps every segment in place.
Distribute navigation and settings tabs evenly within the rounded frame.
Give the frame a one-physical-pixel outline at 50% opacity and a slight shadow.
On Windows, use standard Mica behind the title bar, navigation rail and footer
so the wallpaper contributes a subtle tint beside the document.
Use denser in-app Acrylic for dialogs, color and theme pickers, and popup
menus. Keep the reader and source canvases opaque for text contrast.
Use Windows-owned file pickers for opening or saving files and selecting folders.

```mermaid
flowchart LR
    Rail["Left rail"] --> Pages["Pages and folder search"]
    Rail --> Outline["Document outline"]
    Rail --> Find["Find in document"]
    Modes["Title bar view selector"] --> Viewer["Active reader, code, split or map"]
    Viewer --> Zoom["Viewer zoom"]
    Viewer --> Preview["Embedded document or Mermaid preview"]
    Preview --> LocalZoom["Preview zoom"]
```

## Screens

| Area | Renderings |
| --- | --- |
| Start and reader | [Start](01-avvio.png) · [Read](02-leggi.png) |
| Navigation and search | [Pages and outline](03-pagine-indice.png) · [Find in document](04-ricerca.png) |
| Source | [Code](05-codice.png) · [Split](06-vista-combinata.png) |
| Map | [Graph and inspector](07-mappa.png) · [Document previews](08-anteprime-mappa.png) · [Comparison and options](09-confronto-opzioni-mappa.png) |
| Previews and assistant | [Mermaid](10-mermaid.png) · [AI assistant and preview](11-assistente.png) |
| Settings | [Appearance](12-impostazioni-aspetto.png) · [Document](13-impostazioni-documento.png) · [AI and connection check](14-impostazioni-ai-verifica.png) |
| Appearance and identity dialogs | [Folder appearance and paper](15-aspetto-cartella-carta.png) · [About MarkVibe](16-informazioni.png) |
| Commands and system pickers | [Menus and export](17-menu-esporta.png) · [Open file, select folder and Save As](18-finestre-file-windows.png) |
| Confirmations | [Document changes](19-conferme-documento.png) · [Map changes and file associations](20-conferme-mappa-associazioni.png) |

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\design\focus\README.md`<br>
> **Path relative to the MarkVibe application root** `docs/design/focus/README.md`
