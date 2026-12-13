# Optional local image worker. The launcher owns the enable/disable preference.
Set-StrictMode -Version Latest

function Get-CreativePaths {
    param([Parameter(Mandatory)][string]$Root, [ValidateSet('cpu','cuda')][string]$Backend)

    $directory = Join-Path $Root 'runtime\creative'
    $paths = [ordered]@{
        Executable = Join-Path $directory "$Backend\sd-cli.exe"
        Diffusion = Join-Path $directory 'models\flux-2-klein-4b-Q8_0.gguf'
        Vae = Join-Path $directory 'models\flux2_ae.safetensors'
        Encoder = Join-Path $directory 'models\Qwen3-4B-Q4_K_M.gguf'
    }
    # The installer can reuse the chat kit's verified Qwen model without duplicating it.
    $selection = Join-Path $directory 'encoder.txt'
    if ([IO.File]::Exists($selection)) {
        $relative = [IO.File]::ReadAllText($selection).Trim()
        if ($relative -notmatch '^models\\(?:[A-Za-z0-9_-]+\\)?Qwen3-4B-Q4_K_M\.gguf$') {
            throw 'Invalid creative encoder reference. Run Install-Creative.ps1 again.'
        }
        $paths.Encoder = Join-Path $Root $relative
    }
    foreach ($file in $paths.Values) {
        if (-not [IO.File]::Exists($file)) {
            throw "Missing $([IO.Path]::GetFileName($file)). Run scripts\Install-Creative.ps1 -Backend $Backend."
        }
    }
    return [pscustomobject]$paths
}

# Hold the original process handle so a recycled PID cannot keep the worker alive.
function Get-CreativeChatProcess {
    param([string]$Root, [int]$ChatPid, [int]$ChatPort)
    $chat = [Diagnostics.Process]::GetProcessById($ChatPid)
    $null = $chat.Handle
    $expected = @((Join-Path $Root 'runtime\llama-server.exe'), (Join-Path $Root 'runtime\cpu\llama-server.exe'))
    if ($chat.HasExited -or $chat.Path -notin $expected) { throw 'The selected chat process does not belong to this kit.' }
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $ChatPid" -ErrorAction Stop
    if ($processInfo.CommandLine -notmatch ('(?:^|\s)"?--port"?\s+"?' + $ChatPort + '"?(?:\s|$)') -or
        $processInfo.CommandLine -notmatch '(?:^|\s)"?--host"?\s+"?127\.0\.0\.1"?(?:\s|$)') {
        throw 'The chat must be bound to this loopback port.'
    }
    return $chat
}

function Get-CreativeStatus {
    param([Parameter(Mandatory)][string]$Root)
    $available = $false
    foreach ($backend in @('cpu','cuda')) {
        try { $null = Get-CreativePaths -Root $Root -Backend $backend; $available = $true; break }
        catch { continue }
    }
    $status = [pscustomobject]@{ Running = $false; Available = $available; Port = 0; Backend = ''; ProcessId = 0; StopEvent = '' }
    $path = Join-Path $Root 'temp\creative-session.json'
    if (-not [IO.File]::Exists($path)) { return $status }
    try {
        $saved = [IO.File]::ReadAllText($path) | ConvertFrom-Json -ErrorAction Stop
        $process = [Diagnostics.Process]::GetProcessById([int]$saved.pid)
        if ($process.StartTime.ToUniversalTime().Ticks -eq [long]$saved.birth -and
            $process.Path -eq (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -and
            $saved.stop -cmatch '^Local\\PortableCreative-[a-f0-9]{32}$') {
            $status.Running = $true
            $status.Port = [int]$saved.port
            $status.Backend = [string]$saved.backend
            $status.ProcessId = $process.Id
            $status.StopEvent = [string]$saved.stop
        }
    }
    catch { return $status }
    return $status
}

function Start-CreativeServer {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][ValidateRange(1024,65534)][int]$ChatPort,
        [Parameter(Mandatory)][int]$ChatPid,
        [Parameter(Mandatory)][ValidateSet('cpu','cuda')][string]$Backend
    )
    $null = Get-CreativePaths -Root $Root -Backend $Backend
    if ((Get-CreativeStatus -Root $Root).Running) { throw 'The local image service is already running.' }
    $shell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $scriptFile = Join-Path $Root 'scripts\CreativeServer.ps1'
    $arguments = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"' + $scriptFile + '"'),
        '-ChatPid', $ChatPid, '-ChatPort', $ChatPort, '-Backend', $Backend)
    $null = [IO.Directory]::CreateDirectory((Join-Path $Root 'logs'))
    $errorLog = Join-Path $Root 'logs\creative-startup.log'
    $process = Start-Process -FilePath $shell -ArgumentList $arguments -WorkingDirectory $Root -PassThru -WindowStyle Hidden -RedirectStandardError $errorLog -ErrorAction Stop
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (-not $process.WaitForExit(150)) {
        $status = Get-CreativeStatus -Root $Root
        if ($status.Running -and $status.ProcessId -eq $process.Id) {
            Write-Host "Local images ready on 127.0.0.1:$($status.Port) ($Backend)." -ForegroundColor Green
            return
        }
        if ([DateTime]::UtcNow -gt $deadline) {
            throw 'Local images are still starting. Check status before restarting the service.'
        }
    }
    throw "Could not start local images. Check $errorLog"
}

function Stop-CreativeServer {
    param([Parameter(Mandatory)][string]$Root)
    $status = Get-CreativeStatus -Root $Root
    if (-not $status.Running) { return }
    try {
        $process = [Diagnostics.Process]::GetProcessById($status.ProcessId)
        $signal = [Threading.EventWaitHandle]::OpenExisting($status.StopEvent)
        try { $null = $signal.Set() } finally { $signal.Dispose() }
        if (-not $process.WaitForExit(15000)) { throw 'The image worker is still stopping. Do not unplug the drive.' }
    }
    catch { if ((Get-CreativeStatus -Root $Root).Running) { throw } }
}

Export-ModuleMember -Function Get-CreativeStatus, Start-CreativeServer, Stop-CreativeServer, Get-CreativePaths, Get-CreativeChatProcess
