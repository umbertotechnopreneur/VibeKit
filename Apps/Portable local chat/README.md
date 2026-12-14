<!-- File: README.md | Date: 2026-10-27 | Author: Umberto Giacobbi
Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
Proprietary launcher/documentation. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
Third-party software and models retain their original licenses. -->

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/README.md`

# Portable local chat and API

**Portable Windows x64 chat with llama.cpp b11669, a terminal launcher and a browser interface.** The launcher is framework-dependent and needs the [Microsoft .NET 10 Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Copy the whole kit, including its DLLs, to move an existing installation. CPU and optional NVIDIA CUDA backends are available.

## Chat

1. Run `artifacts/launcher/PortableLocalChat.exe` in a terminal or open it from Explorer. Use the arrow keys to navigate, Enter to select and Esc to go back.
2. Choose **Start server**, then **Open chat in browser**. Choose **Models** first when no GGUF is selected.
3. Choose **Stop server** before unplugging the drive. Exit closes the terminal launcher and leaves the server running.

The chat runs on loopback and browser history stays with the current browser profile. Image editing in chat requires the custom interface in `artifacts/web-ui`. The engine uses its embedded chat if the custom interface is absent.

Conversation exports use versioned JSONL, either on its own or inside a ZIP. The importer also accepts JSONL and ZIP exports from earlier versions of this kit. Imports validate message and attachment data, check the conversation tree and keep existing messages when IDs overlap.

SmolLM2 135M is a very small English model. Treat it as an experiment for basic chat and simple instructions; Italian, reliable decisions, tools and complex reasoning are not established. Its GGUF file size is not total memory use.

## Generate or transform a photo with Image Gen

1. In the launcher, open **Setup → Creative models → Stable Diffusion XL**. Select **Download missing files** if needed and confirm the download. The launcher downloads the [official SDXL 1.0 checkpoint](https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0) (6.94 GB), verifies its SHA-256 and scans it with Microsoft Defender before adding it to the kit.
2. Choose **Use this model on next start** and start or restart the chat server so it loads the selected image model when needed.
3. Ask in the chat for a photo, for example “Create a photo of Venice at sunset with soft reflections on the water”. To transform a photo, attach a PNG, JPEG or WebP and describe the result you want. You can also ask to change the most recent image in the conversation. The **Image Gen** button selects the image workflow explicitly and shows **Creativity** when you attach a photo. A lower value keeps more of the source. A higher value gives SDXL more freedom to change it.
4. Open the result in chat to view it at full size or choose **Download PNG**. The prompt, attachment and generated PNG stay in the local browser history. After setup, generation works offline.

The image orchestrator sends the active request and attachment IDs to the local chat model with a dedicated system prompt. That model identifies the intent, prepares the SDXL description and can ask for a missing subject or reference. The orchestrator checks the model's decision before calling the image service. An earlier image is considered when the user asks to work with it or is answering a clarification. The image service receives the prepared prompt and, for a transformation, the selected image.

## Edit an image in chat

Select a local vision model and attach a PNG, JPEG or WebP. Describe all the changes in one message. The reply contains one edited PNG. Click the image to zoom or choose **Download PNG**. Send another request in the same conversation to edit that result.

For a precise edit, the local model reads the prompt and any pending questions and separates the request into individual changes. Your messages supply the literal replacement text and new table values.

If a target is ambiguous, reply with a product code, the surrounding text or a crop showing a nearby label. A pasted detail can answer the question on its own. The app keeps the full page and the other pending edits through successive questions. If two items look identical, include enough of the surrounding row to distinguish them. To switch documents after the result, attach the new page.

### Local image architecture

```mermaid
flowchart TB
    subgraph Browser["Browser · owns the chat branch, attachments and output"]
        Chat["Chat store · active branch, files and replies"]
        Host["Image orchestrator · collects context, validates plans and dispatches tools"]
        Paint["Document tools · select edits and compose one working copy"]
    end
    subgraph Workers["Browser workers · transient local image tiles"]
        OCR["PP-OCRv5 Latin · text and coordinates"]
        LaMa["LaMa ONNX · paper reconstruction"]
    end
    subgraph Loopback["Local services · model weights stay on this PC"]
        Model["llama.cpp · intent planning, vision tool selection and review"]
        Creative["Image service · SDXL generation and transformation, or FLUX and Ideogram for creative edits"]
    end
    Chat -->|Prompt, attachments and optional Image Gen selection| Host
    Host -->|Dedicated system prompt, branch text and attachment IDs| Model
    Model -->|Proposed intent, SDXL prompt and reference ID| Host
    Host -->|Inspection or precise edit plan and source| Paint
    Paint -->|Document previews, OCR or comparison images| Model
    Model -->|Tool selection or review| Paint
    Paint -->|Page or crop| OCR
    OCR -->|Lines and boxes| Paint
    Paint -->|Paper tile and stroke mask| LaMa
    LaMa -->|Inferred paper| Paint
    Paint -->|Visual edit prompt and reference crop| Creative
    Creative -->|Redrawn region| Paint
    Paint -->|Document answer or finished PNG| Host
    Host -->|SDXL prompt and optional reference with strength| Creative
    Creative -->|Progress or finished PNG| Host
    Host -->|Question, answer or final PNG| Chat
```

### How an image request moves through chat

```mermaid
flowchart TD
    A[New chat message] --> B{Image Gen selected, image context or likely image request?}
    B -->|No| C[Regular chat]
    B -->|Yes| D[Local model identifies intent and returns a plan]
    D -->|Other conversation| C
    D -->|Missing details| E[Ask a question in chat]
    E -->|User reply| A
    D -->|Create a new image| F[Validate and call generate_image with the SDXL prompt]
    D -->|Transform a photo| G[Validate the reference and call transform_image with prompt and strength]
    D -->|Inspect or edit precisely| H[Select and validate document tools]
    H -->|Read or zoom| I[Return observations]
    I --> H
    H -->|Ambiguous target| E
    H -->|Inspection| J[Return an answer]
    H -->|Edits ready| K[Apply changes to one copy and review]
    F --> L[Return the PNG to the chat branch]
    G --> L
    K --> L
```

For a new image, `generate_image` takes the SDXL prompt. For a transformation, `transform_image` also uses a reference from the current conversation and its creativity setting. Ordinary text-only turns go to the image planner when they contain cues for an image request. The planner decides whether the user is asking for an image or discussing the subject.

The app supplies each available document function with a description and a parameter schema. The model can call `inspect_image` to zoom and `read_text` to get OCR lines. A read-only request has no editing tools. For each change the model can choose `replace_text`, `insert_table_row`, `remove_object` (LaMa) or `edit_image` (the creative model selected in Setup), depending on local components. If the local template lacks native function calling, the same model can submit the same function and arguments as JSON.

The app combines replacements on the same line before drawing it and reuses one OCR worker for the operation. Visual changes run first. If they change the page, the app confirms the position and text of the precise targets again. Table insertions run last. The app keeps intermediate images private and flags inconclusive results under the final PNG.

### How printed text follows damaged paper

1. The browser estimates size, spacing, baseline and ink colour from the scan. When it can isolate individual glyphs, it compares their outlines, stroke contrast, terminals and tilt with local fonts. Joined characters use the whole word. Longer replacements can use empty space up to a gutter before the next printed element.
2. Before removing ink, the compositor looks for a matching ridge and shadow on opposite sides of the field. It traces the fold across the original strokes and small gaps. LaMa then reconstructs paper under the old ink. Multiple changes share one worker for the turn. If neural repair is unavailable or the paper is transparent, the browser interpolates between nearby pixels and reports the fallback.
3. The compositor uses the traced ridge, local lighting and toner fractures to displace and shade the new print. Each trial starts with the same reconstructed paper. Fully hidden fibres and the original three-dimensional geometry cannot be recovered exactly from a single scan.
4. The local vision model compares the source with a proof of its original wording for typography and with the actual replacement for fold continuity. It can request a different font, stroke weight or fold intensity. The browser keeps the highest scoring trial and stops at a full match, when alternatives run out, or at the quality setting's attempt limit (four by default). The proof stays private. OCR separately reads back the final lines. If either review is inconclusive, inspect the full-size result. These checks precede any requested table insertion, which uses the separate layout engine.

The synthetic **Cartiera del Borgo** sample lives in `artifacts/samples/cartiera-pieghe.png`. Attach only the PNG to chat. The companion `cartiera-pieghe.json` records the generation prompt, approximate locations and review cases for the human evaluator. The image tools do not read it. Try a longer name across the diagonal crease, a time across the horizontal ridge and a product change that needs a row code.

### Example prompts

| Message | What happens |
|---|---|
| Cambiami l’ora alle 14:30 e Umberto in Pippo | Both substitutions appear on the same page. If the assistant asks which name, paste a detail of that row. |
| Sostituisci questo prodotto con Pippo | Attach the full page and a crop identifying the product. The crop is a reference for the edit on the full page. |
| Cambiami Umberto in Pippo | Local OCR finds the original text and the app replaces it on the matching line. |
| Cambiami l’ora alle 14:30 | The app updates a single printed time. For several times, specify both values, for example **Change 09:00 to 14:30**. |
| Cambiami l’ora | The assistant asks for the time. Reply with **14:30**. |
| Change the date to 25 MAY | The vision model locates the original text and OCR checks it. |
| Add a row with Penne, PE101, 5, D08 to the table | The app locates the table and inserts a row when it can confirm the layout. |
| Cambia lo sfondo in una spiaggia | The selected creative model redraws the image using the attachment as reference. |

For exact text edits, give the new value. If the same text appears more than once, include the original value and enough context to identify it. The local reader uses PP-OCRv5 Latin. Recognition, fonts and background matching are estimates. Review the result at full size. Edits have no automatic highlights or watermarks.

SDXL, FLUX and Ideogram process references up to 1,024 pixels per side on CUDA or 512 on CPU. A creative edit can change text within its target region. The selected model starts with chat when enabled. It loads weights during image requests on the local service at the chat port plus one. Exact text replacement uses the document tools.

The original file stays unchanged. The browser stores the attached image and the edited PNG in local chat history. Image limits are 100 MiB, 40 megapixels and 8,192 pixels per side. Metadata and color profiles may change. Keep personal data out of shared conversations and exported kits.

## Live activity

Expand the activity strip on a chat completion to see timing and available engine counters. The bars share one time scale. Percentages refer to the current phase when its total is known. Free-form generation displays observed tokens and speed.

## Set up another Windows x64 PC

Open **Setup** and choose **Export a clean kit**. Select a new directory on a writable NTFS or exFAT volume. The export contains the launcher, app-local Visual C++ libraries, licenses and the compiled chat interface, with empty model and settings selections. For an offline move, stop the server and copy the complete working installation.

| Page | Use |
|---|---|
| Setup | Install a CPU or CUDA runtime, OCR or LaMa. Choose a local creative model or download the required files. |
| Models | Choose a local GGUF or download a model from Hugging Face. For images, choose its matching projector. |
| Settings | Select CPU or CUDA, context size, port and the optional document folder. |
| Storage | Browse logical folder sizes and preview model deletion. |
| Diagnostics | Inspect memory, storage, NVIDIA VRAM and the latest server log. |

Downloads require internet access and Microsoft Defender. Confirm each download in the launcher. The transfer shows bytes and percentage in place. Retry the same selection to resume its partial download. Transfers allow up to three minutes for response headers and five minutes without data, with no fixed duration for an active transfer. The launcher checks SHA-256 and scans files before using them.

To rebuild the web UI from source on a development PC with the local Node.js dependencies already present, run `.\artifacts\launcher\PortableLocalChat.exe build-ui`. The command preserves installed OCR and LaMa files when it publishes the new build.

### Ideogram 4.6 Dev

Open **Setup → Creative models → Ideogram 4.6 Dev** to see the files for the selected CPU or CUDA backend. Use the download action or place the files below manually. The official repository requires Hugging Face sign-in and acceptance of the model terms. Review the [model terms](https://huggingface.co/ideogram-ai/Ideogram-4.6-dev) for the quantized weights.

| Component | Location inside the kit |
|---|---|
| [stable-diffusion.cpp Windows x64 release with Ideogram 4.6 support](https://github.com/leejet/stable-diffusion.cpp/releases) | Place `sd-cli.exe` with its companion DLLs in `runtime/creative/ideogram/cpu/` or `runtime/creative/ideogram/cuda/` according to the downloaded backend. |
| [Ideogram 4.6 Dev Q4_K_M GGUF](https://huggingface.co/leejet/Ideogram-4.6-dev-GGUF) | `runtime/creative/models/ideogram_4.6-Q4_K_M.gguf` (about 5.81 GB). |
| [Qwen3-VL 8B Instruct Q4_K_M encoder](https://huggingface.co/Qwen/Qwen3-VL-8B-Instruct-GGUF) | `runtime/creative/models/Qwen3VL-8B-Instruct-Q4_K_M.gguf`. Setup also finds the existing kit download of the same file under `models/`. |
| [FLUX.2 VAE](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/ideogram4.md#model-files) | `runtime/creative/models/flux2_ae.safetensors`, shared with FLUX.2 Klein. |

Run a targeted Microsoft Defender scan of any files you import manually. Once the files are in place, select Ideogram and restart chat. Generation and editing use the local files offline. The GGUF file size describes disk usage. Inference also needs memory for the encoder, VAE, sampling and the active chat model.

## Document editing

The local document service is disabled by default. In **Settings → Documents**, choose an existing folder, save your changes and restart the server. The model can read direct `.txt` and `.md` files, list Word `.docx` paragraphs and save new copies. The selected model must support tool calls.

The service accepts text files up to 1 MiB and limits access to direct files, excluding subfolders and links. It reads text using Unicode detection and strict UTF-8 otherwise. New text files are written as UTF-8. DOCX inputs are limited to 32 MiB, 128 MiB expanded and 2,000 paragraphs. Paragraph replacement currently supports only a single plain text run and rejects complex paragraph structures. Signed, encrypted and unsupported documents are rejected. The archive is copied before modification, but full formatting fidelity is not guaranteed. The chosen folder path cannot contain junctions or symbolic links. The access restrictions use filesystem checks and are not an operating-system sandbox. Another local process could change paths concurrently. The tools are accessible through the local server when enabled, so select only a folder appropriate for that access. A configuration file containing its path is written to `temp/documents-mcp.json`.

Review documents before relying on the result. Complex Word layouts, formulas, Excel and PowerPoint editing remain outside the scope of the text service.

## API

| Setting | Value |
|---|---|
| API type | OpenAI-compatible Chat Completions |
| Base URL | `http://127.0.0.1:8080/v1` |
| Model | `local-model` |
| API key | None; use `local` only if a client requires a placeholder |
| Chat | `POST /v1/chat/completions` |
| Models | `GET /v1/models` |

Request body: `{"model":"local-model","messages":[{"role":"user","content":"Say hello."}],"max_tokens":64,"stream":false}`.

Only this computer can reach the endpoint: binding remains `127.0.0.1`. LAN exposure and firewall changes are not configured. The engine also documents Responses; that route and complete OpenAI feature equivalence have not been tested.

## Settings and models

Use **Settings** or edit `settings.json` while stopped. The overview shows the selected model and backend. Internal paths stay relative when the kit moves.

- **CPU** uses the separate `runtime/cpu` build with zero GPU layers.
- **CUDA** uses the NVIDIA build in `runtime/` and needs a compatible driver.
- **Intel NPU/GPU and Vulkan:** dedicated acceleration is not installed; these PCs can use CPU mode. Acceleration and speed on each owner's machine remain untested.
- **Models** lists local GGUFs, provides download presets and accepts a public Hugging Face repository as `owner/name`.

Run these commands from the kit folder. Substitute `chat` or `creative` for `all` to limit model cleanup.

```text
.\artifacts\launcher\PortableLocalChat.exe status
.\artifacts\launcher\PortableLocalChat.exe start
.\artifacts\launcher\PortableLocalChat.exe stop
.\artifacts\launcher\PortableLocalChat.exe size
.\artifacts\launcher\PortableLocalChat.exe nuke models all
```

`nuke` previews the file count and size. Add `--yes` after reviewing the preview to delete the files. Deletion requires the server to be stopped and applies only to weight files inside the selected kit's model folders.

Build the Windows x64 launcher from source with `dotnet publish launcher/PortableLocalChat.csproj -c Release -r win-x64 --self-contained false --artifacts-path artifacts/launcher-build -o artifacts/launcher`. Use the [shared local signing procedure](../../docs/windows-development-signing.md) for the executable.

| Folder | Contents |
|---|---|
| `runtime/cpu/` | CPU engine, CPU variants, app-local Microsoft runtime |
| `runtime/` | Optional existing NVIDIA/CUDA engine and libraries |
| `models/` | GGUF files, source manifests and original model notices |
| `launcher/`, `artifacts/launcher/` | C# source and published terminal launcher |
| `cache/`, `temp/`, `logs/` | Engine cache, temporary files and local evidence |
| `downloads/`, `licenses/` | Source archives, inventories and third-party notices |

A short CPU chat, API and local UI asset checks passed on the current Windows VM; this does not establish Pentium, RTX 4060, NPU or second-PC performance. See [PORTABILITY.md](PORTABILITY.md) for evidence and [INSTALLATION.md](INSTALLATION.md) for package provenance. No Armata application code was changed or connected to this model.

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/README.md`
