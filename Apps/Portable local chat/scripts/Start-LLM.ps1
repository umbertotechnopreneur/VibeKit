# File: Start-LLM.ps1 | Date: 2026-10-27 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

[CmdletBinding()]
param([string]$ModelPath)

$ErrorActionPreference = 'Stop'
try {
    $root = Split-Path -Parent $PSScriptRoot
    Import-Module (Join-Path $PSScriptRoot 'PortableLLM.psm1') -Force -DisableNameChecking
    $root = Resolve-LLMRoot -Root $root
    $settings = Get-LLMSettings -Root $root
    if ([string]::IsNullOrWhiteSpace($ModelPath)) { $ModelPath = $settings.selected_model }
    if ([string]::IsNullOrWhiteSpace($ModelPath)) {
        $models = @(Get-LLMModels -Root $root)
        if ($models.Count -eq 0) { throw 'No GGUF model installed. Run LLM.cmd and choose Download from Hugging Face, or copy a GGUF into models.' }
        if ($models.Count -eq 1) { $ModelPath = $models[0].Path }
        else {
            & (Join-Path $root 'LLM.ps1') -Action Select
            $settings = Get-LLMSettings -Root $root
            $ModelPath = $settings.selected_model
            if (-not $ModelPath) { return }
        }
    }
    Write-Host ('OpenAI base URL: http://127.0.0.1:{0}/v1' -f $settings.port) -ForegroundColor Cyan
    Write-Host ('API model name: ' + $settings.model_alias)
    Write-Host 'Keep this console open. Ctrl+C stops the foreground server.'
    Start-PortableLLM -Root $root -ModelPath $ModelPath -Foreground
}
catch {
    Write-Host ('Error: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
