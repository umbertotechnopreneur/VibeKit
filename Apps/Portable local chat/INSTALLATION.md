<!-- File: INSTALLATION.md | Date: 2026-10-27 | Author: Umberto Giacobbi
Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
Third-party software and models retain their original licenses. -->

# Installed package and verification

**Windows x64, llama.cpp 0.7.0-dev / b11669 / commit 620d2225c.** The default CPU engine and selected 135M model support local chat without installing a graphics runtime. Instructions: [README.md](README.md).

| Component | Source and verification |
|---|---|
| CPU engine | Official `llama-b11669-bin-win-cpu-x64.zip`, published SHA256 matched; archive and extracted files scanned with Defender, exit 0/no threats. `downloads/cpu-runtime-source.json`, `cpu-runtime-files.json`; logs `cpu-archive-defender-native-path.txt`, `cpu-files-defender.txt`. The earlier forward-slash scan failed; the native-path scan is the successful evidence. |
| Optional CUDA engine | Existing official b11669 CUDA 12.4 engine/runtime archives; matching published hashes in `downloads/sources.json`. Original targeted first-import evidence retained under `logs/first-import-*`; current CPU delivery does not require these libraries. |
| Microsoft runtime | Existing app-local x64 redistributable DLLs, version 14.52.37025, with recorded valid Microsoft signatures. Copies in `runtime/cpu` match `downloads/microsoft-runtime.json` hashes. Observed server loads its local VC/OpenMP DLLs. Windows system DLLs remain OS prerequisites. |
| SmolLM2 135M | `bartowski/SmolLM2-135M-Instruct-GGUF`, Q4_K_M, 105,454,432 bytes. Revision/hash in the model's `source.json` and `downloads/SmolLM2-135M-metadata.json`. Targeted import and notice scans passed. Quantizer README, base model README and Apache 2.0 license retained beside the model. |
| Qwen pack | Three official Qwen files, 8,164,510,432 bytes; original notices, pinned revisions, matching hashes and targeted scans in `downloads/model-pack-20261027.json`. These models were not loaded in this delivery. |
| Launcher | Existing numbered menu extended with explicit CPU/CUDA selection, relative paths and owned-process stop. Fixed Windows PowerShell 5.1 root initialization. Syntax parsing and CPU start/API/stop checks passed; browser interaction was not exercised. |

Upstream engine: [official release](https://github.com/ggml-org/llama.cpp/releases/tag/b11669). Base model: [HuggingFaceTB](https://huggingface.co/HuggingFaceTB/SmolLM2-135M-Instruct); GGUF: [bartowski](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF). The base repository declares Apache 2.0; its standalone LICENSE path was absent, so the unmodified license text comes from [Apache](https://www.apache.org/licenses/LICENSE-2.0.txt).

No whole-PC scan, antivirus exclusions, driver installation, service, startup task, registry or firewall change was made. Normal starts do not repeat import scans. New versions/models need their own source/hash record and targeted scan. Logs and temporary files can contain local usage information; OS and browser records can exist outside this folder.

Measured runtime evidence and unverified hardware: [PORTABILITY.md](PORTABILITY.md). Compilation is not applicable to downloaded binaries; installation checks do not establish compatibility with every PC.