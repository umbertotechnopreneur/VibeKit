<!-- File: README.md | Date: 2026-10-27 | Author: Umberto Giacobbi
Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
Proprietary launcher/documentation. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
Third-party software and models retain their original licenses. -->

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/README.md`

# Portable local chat and API

**Portable Windows x64 chat with llama.cpp b11669 and a browser interface.** CPU and optional NVIDIA CUDA backends are available. Copy this whole folder to another Windows x64 PC, including its DLLs. Windows itself and a browser remain host requirements; other operating systems are not included.

## Chat

1. Open **LLM.cmd**, review the selected model and backend, and choose **1 / Start server**. Allow time for the model to load.
2. Choose **9 / Open browser chat**, or visit `http://127.0.0.1:8080` manually.
3. Choose **2 / Stop server** before unplugging the drive. Closing the menu leaves the server running.

Alternatively, open **Start-LLM.cmd** for a foreground session. Keep the console open and stop it with **Ctrl+C**. The chat runs on loopback and browser history stays with the current browser profile. Image editing in chat requires the custom interface in `artifacts/web-ui`. If that folder is missing the launcher falls back to the standard embedded chat.

SmolLM2 135M is a very small English model. Treat it as an experiment for basic chat and simple instructions; Italian, reliable decisions, tools and complex reasoning are not established. Its GGUF file size is not total memory use.

## Edit an image in chat

Select a local vision model and attach a PNG, JPEG or WebP. Describe all the changes in one message. The reply contains one edited PNG. Click the image to zoom or choose **Download PNG**. Send another request in the same conversation to edit that result.

The local model reads the prompt and any pending questions and separates the request into individual changes. Your messages supply the literal replacement text and new table values. An ordinary conversation without an image skips this step.

If a target is ambiguous, reply with a product code, the surrounding text or a crop showing a nearby label. A pasted detail can answer the question on its own. The app keeps the full page and the other pending edits through successive questions. If two items look identical, include enough of the surrounding row to distinguish them. To switch documents after the result, attach the new page.

### Local image editing architecture

```mermaid
flowchart TB
    subgraph Browser["Browser · owns the chat branch, attachments and output"]
        Chat["Chat store · page and reference crops"]
        Host["Planner and tool dispatcher · validate user values"]
        Paint["Print compositor · font fit and paper relief"]
        Draft["Working copy · one PNG per turn"]
    end
    subgraph Workers["Browser workers · transient local image tiles"]
        OCR["PP-OCRv5 Latin · text and coordinates"]
        LaMa["LaMa ONNX · paper reconstruction"]
    end
    subgraph Loopback["Local services · model weights stay on this PC"]
        Model["Selected llama.cpp model · plan, select and review"]
        Creative["Optional image service · FLUX or Ideogram"]
    end
    Chat -->|Message and images| Host
    Host -->|Prompt, previews or paired close-ups| Model
    Model -->|Plan, tool arguments or review| Host
    Host -->|Page or crop| OCR
    OCR -->|Lines and boxes| Host
    Host -->|Validated text changes| Paint
    Paint -->|Paper tile and stroke mask| LaMa
    LaMa -->|Inferred paper| Paint
    Paint -->|Local pixels| Draft
    Host -->|Visual request and reference| Creative
    Creative -->|Redrawn region| Draft
    Draft -->|Candidate for review| Host
    Host -->|Question, answer or final PNG| Chat
```

### How an image request moves through chat

```mermaid
flowchart TD
    A[Message with an image in this branch] --> B[Local model clarifies the task]
    B -->|Unrelated message| C[Regular chat]
    B -->|Missing value| D[Ask a question in chat]
    D -->|User reply| B
    B -->|Image task| E[Model considers each change on the full page]
    E -->|Read or zoom| F[Return observations to the model]
    F --> E
    E -->|Question about the image| G[Answer in chat]
    E -->|Ambiguous target| D
    E -->|Edit| H[App checks the tool name and arguments]
    H -->|More changes| E
    H -->|All changes ready| I[Apply changes to one copy and review the result]
    H -->|Invalid| D
    I --> J[Return the PNG with a notice if unconfirmed]
```

The app supplies each available function with a description and a parameter schema. The model can call `inspect_image` to zoom and `read_text` to get OCR lines. A read-only request has no editing tools. For each change the model can choose `replace_text`, `insert_table_row`, `remove_object` (LaMa) or `edit_image` (the creative model selected in Setup), depending on local components. If the local template lacks native function calling, the same model can submit the same function and arguments as JSON.

Text replacements share the same original OCR reading. The app combines replacements on the same line before drawing it. Visual changes run first and table insertions run last so the new rows do not shift the original text targets. The app keeps intermediate images private and flags inconclusive results under the final PNG.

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

FLUX and Ideogram process references up to 1,024 pixels per side on CUDA or 512 on CPU. A creative edit can change text within its target region. The selected model starts with chat when enabled. It loads weights during image requests on the local service at the chat port plus one. Exact text replacement uses the separate document tools.

The original file stays unchanged. The browser stores the attached image and the edited PNG in local chat history. Image limits are 100 MiB, 40 megapixels and 8,192 pixels per side. Metadata and color profiles may change. Keep personal data out of shared conversations and exported kits.

## Live activity

Expand the activity strip on a chat completion to see timing and available engine counters. The bars share one time scale. Percentages refer to the current phase when its total is known. Free-form generation displays observed tokens and speed.

## Set up another Windows x64 PC

Open **LLM.cmd → 13 / Setup** for hardware, component status and selective installation. To take a lightweight kit to a new PC, choose **8 / Export** and give it a new directory on a writable NTFS or exFAT volume. The parent folder must exist. The kit includes the launchers, local Visual C++ libraries, licenses and built chat interface. It starts with CPU defaults and excludes model weights, engines, OCR weights, LaMa assets, previous settings, logs, caches and documents. For an offline move, stop the server and copy the complete working installation instead. Review any configured document folder before using it on the new PC.

```bat
LLM.cmd -Action Setup -Component Export -Destination "D:\Portable Chat"
```

On the new PC run the commands you need from inside the new folder. Internet access, Windows PowerShell, Windows curl and active Microsoft Defender are required during imports. Confirm the displayed components before downloading. Imports check hashes and scan the new files locally. Opening Setup never starts a model.

| Step | Command | Guidance |
|---|---|---|
| Inspect | `LLM.cmd -Action Setup -Component Status` | Lists local files and current hardware. Use menu 11 for model estimates. |
| Install chat | `LLM.cmd -Action Setup -Component Cpu` | Default on an unknown Windows x64 machine. |
| Use NVIDIA instead | `LLM.cmd -Action Setup -Component Cuda` then `LLM.cmd -Action Settings -Backend cuda` | Requires a compatible NVIDIA driver. Select the backend before configuring a creative model. |
| Download a model | `LLM.cmd -Action Setup -Component Vision` | Option 4 suggests Qwen3-VL 8B Q4_K_M with Q8_0 projector, around 5.8 GB. Options 5 and 6 offer smaller vision models. Menu 5 includes text-only alternatives. |
| Select files | `LLM.cmd -Action Select` | Select the GGUF and the matching projector from the same release. |
| Read printed text | `LLM.cmd -Action Setup -Component Ocr` | Choose 9 in Setup. Around 13 MB, plus ONNX Runtime Web if missing. Works independently of the vision model and Windows OCR. |
| Restore textures | `LLM.cmd -Action Setup -Component Repair` | Optional, around 240 MB of downloads. |
| Select FLUX.2 Klein | `LLM.cmd -Action Setup -Component Flux` | Optional, up to 8 GB. Reuses a compatible verified Qwen3 4B encoder if present. |
| Select Ideogram 4.6 Dev | `LLM.cmd -Action Setup -Component Ideogram` | Option 10 in Setup. Lists required local files and enables the model when they are present. |
| Enable image service | `LLM.cmd -Action Setup -Component Enable` | Starts the selected creative model on the next chat start. |
| Disable image service | `LLM.cmd -Action Setup -Component Disable` | Stops the creative worker. |
| Start | `LLM.cmd -Action Start` | Once the model loads, open the browser with menu 9. |

The clean kit carries the compiled interface. On a development PC with the UI checkout and its local Node.js dependencies already present, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish-WebUI.ps1`. This builds the interface from source and keeps the installed LaMa and OCR files across updates.

### Ideogram 4.6 Dev

Open **LLM.cmd → 13 / Setup → 10 / Ideogram 4.6 Dev** to see the file locations for the selected CPU or CUDA backend. The official repository requires Hugging Face sign-in and acceptance of the model terms for access to its weights. Review the same [model terms](https://huggingface.co/ideogram-ai/Ideogram-4.6-dev) before using the quantized weights.

| Component | Location inside the kit |
|---|---|
| [stable-diffusion.cpp Windows x64 release with Ideogram 4.6 support](https://github.com/leejet/stable-diffusion.cpp/releases) | Place `sd-cli.exe` with its companion DLLs in `runtime/creative/ideogram/cpu/` or `runtime/creative/ideogram/cuda/` according to the downloaded backend. |
| [Ideogram 4.6 Dev Q4_K_M GGUF](https://huggingface.co/leejet/Ideogram-4.6-dev-GGUF) | `runtime/creative/models/ideogram_4.6-Q4_K_M.gguf` (about 5.81 GB). |
| [Qwen3-VL 8B Instruct Q4_K_M encoder](https://huggingface.co/Qwen/Qwen3-VL-8B-Instruct-GGUF) | `runtime/creative/models/Qwen3VL-8B-Instruct-Q4_K_M.gguf`. Setup also finds the existing kit download of the same file under `models/`. |
| [FLUX.2 VAE](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/ideogram4.md#model-files) | `runtime/creative/models/flux2_ae.safetensors`, shared with FLUX.2 Klein. |

Run a targeted Microsoft Defender scan of newly downloaded archives and extracted files before using them. Once the files are in place, use option 10 to select Ideogram and restart chat. Generation and editing use the local files offline. Choose option 5 to return to FLUX. The size of the GGUF file describes disk usage. Inference also needs memory for the encoder, VAE, sampling and the active chat model.

## Document editing

An experimental local document service is available and disabled by default. Choose **12 / Document folder** in `LLM.cmd`, enter an existing folder and restart the server to enable it. Choose the same menu and enter `0` to disable it, then restart. The model can list and read direct `.txt` and `.md` files in that folder and create new files containing revised text. It can also list Word `.docx` paragraphs and create a copy with one supported paragraph replaced. Existing files are never intentionally overwritten. Ask the model to read a named document and save a revised copy under a new name. The selected model must support tool calls.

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

Use menu **6 / Engine settings**, or edit `settings.json` while stopped. The dashboard shows the selected model, context, backend and cache for the next start. Internal paths are relative, so drive letters and folder names can change.

- **CPU:** `LLM.cmd -Action Settings -Backend cpu`. Uses the separate `runtime/cpu` build, selects CPU instructions automatically and forces zero GPU layers. No GPU backend is loaded.
- **NVIDIA:** `LLM.cmd -Action Settings -Backend cuda -GpuLayers auto`. Uses the existing CUDA 12.4 build in `runtime/`; a compatible NVIDIA driver must already exist on that PC. Switch back to CPU when moving to a PC without it. No silent retry after a failed start.
- **Intel NPU/GPU and Vulkan:** dedicated acceleration is not installed; these PCs can use CPU mode. Acceleration and speed on each owner's machine remain untested.
- **Other models:** menu **4** selects the installed Qwen 0.6B Q8_0, 4B Q4_K_M or 8B Q4_K_M. Larger files need more RAM/VRAM; performance is unmeasured. Menu **5** downloads public GGUF files with pinned revisions, hashes and a targeted Defender scan.

Direct commands: `LLM.cmd -Action Start`, `LLM.cmd -Action Stop`, `LLM.cmd -Action Status`, `LLM.cmd -Action Settings -Port 8081`, `LLM.cmd -Help`. Settings apply on the next start; menu **3** restarts. Port conflicts fail without stopping other applications. The bundled menu does not require `E:\tools`.

| Folder | Contents |
|---|---|
| `runtime/cpu/` | CPU engine, CPU variants, app-local Microsoft runtime |
| `runtime/` | Optional existing NVIDIA/CUDA engine and libraries |
| `models/` | GGUF files, source manifests and original model notices |
| `scripts/` | Portable launcher and bundled menu |
| `cache/`, `temp/`, `logs/` | Engine cache, temporary files and local evidence |
| `downloads/`, `licenses/` | Source archives, inventories and third-party notices |

A short CPU chat, API and local UI asset checks passed on the current Windows VM; this does not establish Pentium, RTX 4060, NPU or second-PC performance. See [PORTABILITY.md](PORTABILITY.md) for evidence and [INSTALLATION.md](INSTALLATION.md) for package provenance. No Armata application code was changed or connected to this model.

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/README.md`
