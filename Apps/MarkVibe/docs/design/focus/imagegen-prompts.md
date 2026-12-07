> **File name** `imagegen-prompts.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\design\focus\imagegen-prompts.md`<br>
> **Path relative to the MarkVibe application root** `docs/design/focus/imagegen-prompts.md`

# Focus rendering prompts

ImageGen built-in mode generated each rendering using the Focus option 3 image as the style reference. Each request combined the shared prompt and one view-specific prompt. The final Read image uses a targeted second pass on the first Read output.

## Shared prompt

Use case: ui-mockup. A high-fidelity product design deliverable for MarkVibe, a real Windows 11 desktop Markdown reader. Input image is a VISUAL STYLE REFERENCE only for the approved "Focus" option 3, especially the spare typography, white surfaces, centered compact segmented control, normal Windows caption buttons, and a thin practical icon rail. Work in a consistent light palette: title chrome #f6f6f8, canvas #fff, rail #fafafa, ink #141528, lilac active #e8e2fb, accent violet #6c41cc. Use native-looking Segoe UI type. Only code uses IBM Plex Mono. The main window has a small violet handwritten m logo and the word 'MarkVibe' at left, then a truly centered pale segmented switch 'Leggi', 'Codice', 'Vista combinata', 'Mappa' when a file is open, native Windows caption controls at far right. Never add a second title/header bar, never show reading progress, and never put an 'Indice' dropdown or a full-width search bar above the document. The document starts immediately below title, centered, proportional and generous. Left utility rail shows 4 line glyphs (folder, pages, outline, find) plus a subtle overflow button at bottom. Only one in-document search surface, opened from the rail. Content and names are neutral mock examples only: document 'Workspace handover', sections 'Integration notes', 'Open questions', 'Access references'; prose if needed 'A queued event arrived on 30 November. Provider retention and replay remain unconfirmed.' The UI locale is Italian; type all supplied labels correctly. Keep the five very small but legible footer links when the host window is visible: 'Informazioni su MarkVibe', 'Termini', 'Privacy', 'VibeWare', 'Manifesto'. Consistent IN-PAGE FLOATING CONTROLS, including document, diagram and preview zoom: lightly frosted glass, semi-transparent white with gently blurred content behind it, 8px corner radius, exactly one quiet cool-gray pixel border at 50% opacity, generous soft elevation/shadow extending below. In hover state border strengthens and elevation increases. Zoom bar shows zoom out −, zoom in +, current zoom 100%, distinct horizontal-fit and vertical-fit icons, in an unobtrusive compact capsule floating near bottom INSIDE active viewport over the document, not stretching across screen. If a dialog, use a compact glass frame that maintains strong actual foreground contrast and clear action rows, with restrained backdrop. Use a landscape, high-resolution flat pixel-aligned interface rendering, one window unless the brief explicitly calls for a storyboard. For storyboards use low-contrast off-white background and tidy explicit panel edges, with no artboard title. Do not add faux device frame, fake text, marketing artwork, fabricated counters, decorative heading numbers or a watermark.

## 01-avvio

One large full-window screenshot of the empty/start state. Windows 11 app with small MarkVibe logo/text left and normal caption controls right. The slim utility rail is quiet. Leave mode selector out until a file is open. On white centered canvas show two clearly actionable vertically stacked text rows 'Apri file' (small '.md, .markdown, .mdown') and 'Apri cartella', and the understated optional recent action 'Riapri l’ultimo documento'. Avoid a hero slogan or illustration. There is no zoom bar in an empty view.

## 02-leggi

One large true full-window screenshot of the main Leggi mode. This is the closest evolution of the visual reference: header centers all four modes with Leggi selected on soft lilac; the white reading canvas begins directly beneath the title bar. No strip, index dropdown, progress meter, text-search field or second title bar. Include a centered text column with the English sample heading and bullets, a concrete Markdown table with two rows (System / Reference), and a small inline code token. Show bottom-centered floating glass zoom control overlaying the actual document canvas. Leave equal air on each side. Slim left rail and bottom legal links.

## 03-pagine-indice

A landscape 2-up storyboard with two complete, equally scaled MarkVibe windows. LEFT shows the 'Pagine' side panel open beside a readable document. It has real folder breadcrumb 'Project notes', a tab pair 'Pagine' and 'Indice', scoped 'Cerca nelle pagine', and a short tree of Integration, Testing and Notes folders with 'Handover.md' selected. RIGHT shows the same 'Indice' panel with only a hierarchical section outline, current heading highlighted, and no search box. Make headings 'Integration notes', 'Open questions', 'Access references' readable without truncation. In both the growing panels sit alongside the document, leaving its text usable. No reader-top bar or duplicate outline label. Each document has its own bottom floating zoom control.

## 04-ricerca

One large full-window screenshot of the dedicated FIND mode entered via the highlighted magnifying glass in left rail. All document-search controls are in one slim left panel headed 'Cerca nel documento' with a small × close, one compact search field containing 'event', restrained result count '2 / 5', two quiet previous/next chevrons, and four rows of useful English excerpts that highlight the matching term inline. Current match selected with pale violet. Visible live document on the right shows 'Open questions' and a highlighted active match inside the ongoing prose. No top search area. Show a floating zoom bar centered on the document area. Prioritize a quiet easy-to-scan search experience and a functional rail.

## 05-codice

One full-window screenshot of 'Codice' active, native read-only Markdown source in a Monaco-like pale editor. Small line numbers, human-readable IBM Plex Mono text with violet headings, muted punctuation, and visually modest caret. Real English Markdown for '# Workspace handover', '## Integration notes', '## Open questions' and bullet lines. Full comfortable work area without duplicate workspace title or status clutter. The low floating frosted zoom bar is visibly above the code editor, exact active value 100%. Retain functional rail and Windows caption controls.

## 06-vista-combinata

One full-window 'Vista combinata' screenshot. Two equally readable panes separated by a slim draggable divider. Source left with line numbers and restrained Markdown syntax, rendered document right with the same English headings and paragraphs aligned roughly at the same vertical position. Small pane labels only 'Sorgente' and 'Anteprima'. The reader is focused and its compact glass zoom bar floats at the bottom of that pane; the editor and preview stay mutually aligned. No top index, search, or reading percentage.

## 07-mappa

One full-window wide Mappa screenshot. Left utility rail, centered four-mode header, white and very subtly dotted light lavender canvas. Primary map graph shows three sample Markdown document nodes 'Handover', 'Integration', 'Testing' and links with understated horizontal connectors. Narrow top tool row inside map with 'Trova un documento', 'Adatta mappa', 'Disponi', 'Opzioni della mappa', 'Dettagli'. Right native inspector on selected Handover shows quiet tabs or flat rows 'In entrata', 'In uscita', 'Indice', 'Percorso', 'Altre azioni'. Floating zoom bar bottom center of graph, tiny unobtrusive minimap bottom right with matching glass treatment. No arbitrary business diagram, no heavy dark cards.

## 08-anteprime-mappa

Two desktop app states in a 2-up board. LEFT wide map with selected document and an overlaid true reading preview to the selected node's right: frosted rounded preview frame, compact native top actions 'Indietro', 'Apri documento', 'Chiudi', and its own miniature functional bottom glass zoom bar, separate from map viewport bar. RIGHT narrow app window Mappa compact mode, flat document list with a selected document expanded inline and readable preview below it, with the same zoom controls inside the preview. No zoom bar on the catalog list itself. Keep type large and legible in these crops.

## 09-confronto-opzioni-mappa

Two adjacent realistic Mappa states. LEFT 'Confronta documenti' shows two selected documents' excerpts with clear small file captions, balanced scrollable panes, and floating preview controls. RIGHT Mappa with graph and an open compact 'Opzioni della mappa' flyout near its button, containing functional rows 'Collegamenti', 'Documenti', 'Viste salvate', 'Disposizione della mappa'; also show 'Disponi' and a discreet 'Personalizza scheda' contextual control with an icon and color picker in a separate lower-right region. Use shared glass surface with practical dimensions. Do not cover the graph in cards.

## 10-mermaid

One large realistic screenshot of a Markdown reader scrolled to a native-looking embedded Mermaid preview. Show a single clear small Mermaid flow diagram with English labels 'Receive', 'Validate', 'Publish', 'Retry', proper arrows and one branching decision; the diagram is sitting within a Markdown article, not a separate website. Inside the diagram's viewport place its own bottom floating satin-glass zoom out/in, percentage, fit width/height. Keep document-level glass bar lower at bottom of the full document, make difference in scope obvious by actual positioning. Show discreet disclosure 'Sorgente del diagramma'. Use 8px edges and one restrained border shared by contextual overlay affordances.

## 11-assistente

A 2-up board of docked Assistente AI states in the Windows app in front of the same sample document. Left shows the real input panel on the right, flat rows with 'Richiesta di modifica', two-line text box, 'Modello', 'Impegno di ragionamento', 'Documenti di riferimento', 'Utilizzo dei token', and 'Invia', 'Annulla'. Keep credential actions 'Verifica connessione' and 'Impostazioni' discreet in top. Right shows completed 'Risposta AI' with an actual glass 'Anteprima documento' overlay and full zoom control at its bottom, optional restore/undo/save copy actions as compact native menu. No fake conversational avatars, no unnecessary explanatory text.

## 12-impostazioni-aspetto

One large screen with a centered, crisp MarkVibe-native settings modal over softly dimmed Leggi. Title 'Impostazioni'. Tabs 'Aspetto', 'Documento', 'AI' with Aspetto selected soft lilac. Clean two-column app/personalization controls. Left rows 'Tema dell’app', 'Colori della mappa', 'Superfici Acrylic nella mappa', 'Lingua'; right 'Font dell’interfaccia', 'Font del grafo', 'Font dei documenti'. Show one expanded font picker with 'Segoe UI', 'Georgia', 'Cascadia Mono' displayed in their OWN fonts. Occasional one-pixel section separators, no cards. Bottom 'Ripristina impostazioni' and 'Chiudi'. No autosave notice.

## 13-impostazioni-documento

Same native settings modal size and framing as the previous: 'Impostazioni', tab pair plus AI, 'Documento' selected. Compact two-column groups with 'Stile documento', 'Zoom di lettura', 'Tema documento chiaro', 'Tema documento scuro', 'Tema codice chiaro', 'Tema codice scuro', 'Sottolinea collegamenti' on left; on right 'Workspace', toggles 'Mostra il codice come testo semplice', 'Riapri l’ultimo documento', associations '.md' and '.markdown' with 'Usa MarkVibe' and 'Aggiorna'. Bottom 'Ripristina impostazioni' and 'Chiudi'. Every row aligned with the control it belongs to. No unnecessary explanation, no autosave text.

## 14-impostazioni-ai-verifica

Two app-modal states in a 2-up board, sized for reading. Left 'Impostazioni' with 'Aspetto', 'Documento', 'AI' selected AI. Provider row 'OpenAI / Codex CLI', show a masked example key (only bullets, no API token), field label 'Chiave OpenAI', connection status and 'Verifica chiave OpenAI'. A concise Codex CLI local check row 'Verifica connessione' below where appropriate. Right the actual secondary modal 'Verifica chiave OpenAI' with a compact two-entry transcript (MarkVibe and OpenAI), one finished status 'Connessione riuscita' and 'Chiudi'; a standalone loading state can be a tiny inset showing progress line only if room. Dialogs share same visual system.

## 15-aspetto-cartella-carta

Two native app modal mockups, equal panels. Left 'Aspetto della cartella', small scope path 'Project notes', elegantly aligned fields 'Tema documento chiaro', 'Tema documento scuro', 'Tema codice chiaro', 'Tema codice scuro', 'Sottolinea collegamenti', 'Font dei documenti', and bottom 'Usa valori globali' and 'Chiudi'. Right 'Carta' is a carefully spaced 11-swatch visual picker, starting 'Sfondo del tema' selected, then 'Avorio', 'Carta antica', 'Cotone', 'Pergamena', 'Riciclata', 'Kraft', 'Washi', 'Acquerello', 'Carta da giornale', 'Blu'. Here actual swatches have delicate material textures limited to the swatches. Bottom 'Annulla' and 'Applica carta'.

## 16-informazioni

One centered polished Informazioni su MarkVibe modal, over dimmed main app. Compact identity header with genuine MarkVibe violet handwritten m mark, 'MarkVibe', small 'Versione 0.1.0.75'. Present one short purpose statement in Italian and authorship 'Umberto Giacobbi' with visible link 'umbertogiacobbi.biz'. Two quiet same-weight GitHub links 'MarkVibe' and 'VibeKit'. 'Invia diagnostica' action with separate primary 'Chiudi'. Include small visible Termini, Privacy, VibeWare, Manifesto links. Show a modest accessibility-friendly brand link/icon, not an invented marketing badge.

## 17-menu-esporta

A 2×2 board of realistic native popup menu surfaces with familiar rail and sample Markdown behind. A: folder rail open menu 'Apri file', 'Apri cartella' plus a separate small nearby 'Recenti' submenu with two local example files. B: quiet overflow with 'Indietro', 'Avanti', 'Recenti', 'Esporta', 'Assistente AI', 'Impostazioni', 'Informazioni su MarkVibe'. C: export flyout with 'PDF', 'HTML', 'Salva una copia Markdown', 'Apri nel browser' separate shortcut/context action. D: contextual document row with 'Cerca nel documento', 'Copia percorso', 'Aspetto della cartella', 'Carta', 'Apri nel browser' and a related folder action 'Aggiorna cartella'. Use flat grouped rows and compact frosted native popup frames. Maintain content text readable.

## 18-finestre-file-windows

Single 3-panel landscape board of three Windows system picker roles floating over a very subdued MarkVibe host window. Use generic modern native-dialog conventions, list with small outline folder icons, neutral top path field 'Documenti / Project notes' and columns 'Nome', 'Ultima modifica'. Left 'Apri file', item 'Handover.md' selected and 'Apri' / 'Annulla'. Center 'Seleziona cartella' with 'Project notes' selected and 'Seleziona cartella' / 'Annulla'. Right 'Salva con nome', filename 'Handover.pdf', type 'Documento PDF', 'Salva' / 'Annulla'. These are standard OS-owned functional dialogs; avoid custom glass or inventing MarkVibe branding inside their chrome. Readable, self-contained.

## 19-conferme-documento

Single editorial 2×2 board of four distinct app-owned confirmation dialog states, each fully visible in a faint blurred app context, follow a single restrained native shell with one muted accent. Titles and actions (Italian): 'Elimina file?' • 'Sposta nel Cestino' / 'Annulla'; 'Bozze Markdown non salvate' • 'Scarta bozze' / 'Annulla'; 'Documento modificato su disco' • 'Ricarica' / 'Annulla'; 'Ripristinare il Markdown originale?' • 'Ripristina' / 'Annulla'. Give each exactly one short grounded summary of consequence. Small thin border, rounded shell, stable placement of actions, responsible destructive action contrast. No duplicate titles or status badges.

## 20-conferme-mappa-associazioni

One 3×2 board of five compact, clearly labeled app-owned modal variants with enough space around each, all high legibility. Row 1 the three map cases: 'Layout della mappa non salvato' with actions 'Salva una copia', 'Scarta', 'Resta qui'; 'Ripristinare il layout della mappa?' with 'Ripristina' / 'Annulla'; 'Scartare le modifiche al layout?' with 'Scarta modifiche' / 'Annulla'. Row 2 two .md association outcomes: 'Aprire i file Markdown con MarkVibe?' shows small extension text '.md, .markdown' and 'Sì' / 'No'; 'Associazione non disponibile' with one short status line and 'Chiudi'. Last grid cell left intentionally empty. Consistent actual glass frame, rounded corners, professional localized text, no external branding or watermark.

## Read zoom bar correction

Precise UI screenshot edit for MarkVibe. Keep the entire input image layout, crop, wording, four mode tabs and text column from the supplied screenshot. The ONLY change is the floating zoom control near the bottom of the document. Its glass outline currently has semicircular ends. Replace that outline with a compact straight-sided rounded RECTANGLE with EXACTLY 8 image pixels of corner radius at all four corners, visually similar to a standard squared-off WinUI button frame. Its width is about 300px, height 44px at this image scale, with long visibly straight horizontal AND vertical edges, clearly square corners with only a small 8px fillet. Absolutely no half-circle ends, no capsule, no oval. Keep transparent frosted white glass with a gently visible canvas through it, one-pixel cool gray border at 50% opacity, a noticeable feathered shadow beneath it, and the same controls as the screenshot in the order minus, 100%, plus, fit width icon, fit height icon. The bar is horizontally centered inside the white document viewport. Keep the interface in Italian, with no index/progress strip and no change to any other text, UI spacing or formatting. This is a polished straight-on raster interface rendering.

## Settings and confirmation corrections

### 13-impostazioni-documento

Edit image 1, using image 2 only as the exact Settings layout reference. In image 1 REMOVE the extraneous floating search control at the upper right of the host window, and remove purple selection from the magnifier in the far-left rail because search is closed. The app header continues directly into the document. The Settings modal must use the same three tab labels in the same order and centered position as image 2: “Aspetto”, “Documento”, “AI”. Highlight “Documento” with pale lilac. Workspace is a section heading in the right column, never a tab. Keep the existing document options in image 1 verbatim, along with its two-column form and footer actions “Ripristina impostazioni” and “Chiudi”. Use the exact white/lilac Focus native style, clean blur/scrim. Keep at least a little softly dimmed document visible around the dialog. Correct only these issues. Full front-on Windows app screenshot, high legibility.

### 14-impostazioni-ai-verifica

Edit image 1, using image 2 just for the exact Settings visual layout. The output is a paired storyboard displaying the Settings AI and the separate Verifica chiave OpenAI test modal. In the Settings modal at left, REPLACE the vertical rail of Settings categories with a horizontal centered 3-segment tab row immediately BELOW the title, exactly like image 2. The tabs in order are “Aspetto”, “Documento”, “AI”, with “AI” selected lilac. Preserve the real fields “Provider”, “Chiave OpenAI”, masked bullets only, “Verifica chiave OpenAI” and local “Verifica connessione”. Put footer actions “Ripristina impostazioni” and “Chiudi” in the Settings modal, consistent with image 2. Retain the right connection dialog with two concise transcript rows, one successful result and one “Chiudi” button. Keep the Italian text clear, no additional fake selection groups and no search panel anywhere above the host document. Restrained white Focus frosted-glass surfaces and soft shadows.

### 20-conferme-mappa-associazioni

Precise edit of the supplied MarkVibe dialog storyboard. The five dialog panels, their grid positions and actions stay intact. In the large white area at the upper right, completely REMOVE the floating “Cerca nel documento” search box, its shadow and all its icons. Fill that region with the plain white existing document canvas. Restore the magnifying-glass button in the far-left rail to its ordinary unselected background. There is NO search input on the backdrop. Inside the middle top modal titled “Ripristinare il layout della mappa?”, replace its explanatory sentence with the exact Italian “Ripristina le posizioni e lo stile predefiniti delle schede.” Keep all five dialog titles and actions otherwise the same. Preserve the cropped app window and the five fully visible dialogs.

> **File name** `imagegen-prompts.md`<br>
> **Full path** `E:\vibekit\Apps\MarkVibe\docs\design\focus\imagegen-prompts.md`<br>
> **Path relative to the MarkVibe application root** `docs/design/focus/imagegen-prompts.md`
