<!-- File: PORTABILITY.md | Date: 2026-10-27 | Author: Umberto Giacobbi
Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
Third-party software and models retain their original licenses. -->

> **File name** `PORTABILITY.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\PORTABILITY.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/PORTABILITY.md`

# Portable chat: October 2026 engine evidence

The 135M model ran through the CPU-only portable backend with the original launcher. The [current launcher instructions](README.md) describe the C# terminal version. The observations below cover the earlier implementation on a Windows x64 guest.

| Check | Observed result | Boundary |
|---|---|---|
| Model import | SmolLM2-135M-Instruct Q4_K_M: 105,454,432 bytes, published SHA256 matched, Defender import/notice scans passed. | Quantized by bartowski from HuggingFaceTB; English model, no decision-quality benchmark. |
| CPU installation | Official b11669 CPU archive hash matched; archive/extracted scans passed. App-local VC/OpenMP DLLs loaded. | No global installation. Windows system DLLs remain required. |
| Chat API | Health `ok`, `/v1/models` reports 134,515,008 parameters, short Chat Completions request returned `Hello!`. | Same current VM only; neither representative quality nor Pentium speed established. |
| Browser UI files | HTML, 9.02 MB JavaScript bundle and 0.57 MB CSS returned HTTP 200 locally. | No browser click/render/chat interaction was performed. Browser history is host-browser data. |
| GPU independence | Server executable was `runtime/cpu/llama-server.exe`; loaded CUDA/Vulkan/OpenVINO/SYCL module count was zero. | No NVIDIA, Intel NPU or Vulkan acceleration test. CPU mode forces `--device none --n-gpu-layers 0`. |
| Relocation | Copied CPU files, scripts, settings and relative model into `downloads/portable-check/Tiny Chat Kit`; its CMD launcher and chat succeeded from `C:\Windows`. Optional CUDA executable absent. | Same host/drive; no drive-letter change or physical second-PC test. The copy is test evidence, not a second active server. |
| Stop | Both installation-owned test servers stopped. | Stop before disconnecting; no service or autostart installed. |
| Network | Default API remains `http://127.0.0.1:8080/v1`. | LAN binding, firewall and networking were not changed. |

The first short CPU request used approximately 176 MiB process working set. This is a single observation on a VMware Windows x64 guest with 16 logical processors and about 16 GiB RAM, not a memory ceiling or performance promise. The new CPU start and app-local DLL checks were repeated after the launcher correction; current evidence is below.

## Inspectable records

- [Tiny model/package manifest](downloads/smol135-portable-20261027.json): pinned revision, hashes, license provenance and scans.
- [CPU chat and UI asset evidence](logs/smol135-cpu-chat-20261027.json): real input/output, loaded runtime modules and local HTTP checks.
- [Copied-folder chat evidence](logs/smol135-relocation-20261027.json): space-containing path, different working directory and no CUDA executable.
- [CPU archive source/hash](downloads/cpu-runtime-source.json) and [installed CPU file inventory](downloads/cpu-runtime-files.json).
- [Existing Qwen pack](downloads/model-pack-20261027.json): official 0.6B Q8_0, 4B Q4_K_M and 8B Q4_K_M, 8.16 GB total, with matching hashes/scans/notices. These models were not loaded in this task.

## Remaining limits

- Pentium instruction support, actual 8 GB host use, RTX 4060 and Intel NPU behavior need checks on those machines. CPU builds include generic x64/SSE4.2 and optimized variants; no graphics backend is required by the default path.
- CUDA remains an explicit settings choice and needs an existing compatible NVIDIA driver. Intel/Vulkan acceleration packages are not installed.
- Engine API compatibility is not complete OpenAI equivalence. Responses, tools, constrained decisions, streaming and long conversations were not tested here.
- Local/OpenAI routing, avatar memory and Armata provider changes remain outside this standalone package.

Sources and notices: [installation record](INSTALLATION.md), [llama.cpp release](https://github.com/ggml-org/llama.cpp/releases/tag/b11669), [base model](https://huggingface.co/HuggingFaceTB/SmolLM2-135M-Instruct), [quantizer](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF).

> **File name** `PORTABILITY.md`<br>
> **Full path** `E:\vibekit\Apps\Portable local chat\PORTABILITY.md`<br>
> **Path relative to the VibeKit repository root** `Apps/Portable local chat/PORTABILITY.md`
