# Private browser companion, never registered with MCP or exposed as a model tool.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1024,65534)][int]$ChatPort,
    [Parameter(Mandatory)][int]$ChatPid,
    [Parameter(Mandatory)][ValidateSet('cpu','cuda')][string]$Backend,
    [ValidateSet('flux','ideogram')][string]$Model = 'flux'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Model = $Model.ToLowerInvariant()
$Backend = $Backend.ToLowerInvariant()
Import-Module (Join-Path $PSScriptRoot 'Creative.psm1') -Force
$root = Split-Path -Parent $PSScriptRoot
$chat = Get-CreativeChatProcess -Root $root -ChatPid $ChatPid -ChatPort $ChatPort
$paths = Get-CreativePaths -Root $root -Backend $Backend -Model $Model
$modelName = Get-CreativeModelName -Model $Model
$referenceLimit = if ($Backend -eq 'cpu') { 512 } else { 1024 }
$port = $ChatPort + 1
$origin = "http://127.0.0.1:$ChatPort"
$temp = Join-Path $root 'temp'
$null = [IO.Directory]::CreateDirectory($temp)
$sessionFile = Join-Path $temp 'creative-session.json'
$stopName = 'Local\PortableCreative-' + [guid]::NewGuid().ToString('N')
$stop = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $stopName)
$listener = [Net.HttpListener]::new()
$listener.Prefixes.Add("http://127.0.0.1:$port/")
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$active = $null
$results = @{}

function Send-Reply($Response, [int]$Code, $Payload) {
    $Response.StatusCode = $Code
    $Response.ContentType = 'application/json; charset=utf-8'
    $Response.Headers['Cache-Control'] = 'no-store'
    $Response.Headers['X-Content-Type-Options'] = 'nosniff'
    if ($null -eq $Payload) { $Response.ContentLength64 = 0; return }
    $bytes = $utf8.GetBytes((ConvertTo-Json -InputObject $Payload -Depth 4 -Compress))
    $Response.ContentLength64 = $bytes.Length
    $write = $Response.OutputStream.WriteAsync($bytes, 0, $bytes.Length)
    if (-not $write.Wait(5000)) { $Response.Abort() }
}

function Read-ImageRequest($Request) {
    if ($Request.ContentType -notmatch '^application/json(?:;\s*charset=utf-8)?$' -or
        $Request.ContentLength64 -le 0 -or $Request.ContentLength64 -gt 9MB) {
        throw 'Use JSON with a prompt and optionally one PNG image (up to 6 MiB).'
    }
    $body = [byte[]]::new($Request.ContentLength64)
    $offset = 0
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($offset -lt $body.Length) {
        $read = $Request.InputStream.ReadAsync($body, $offset, ($body.Length - $offset))
        if (-not $read.Wait(2500) -or $read.Result -eq 0 -or $clock.ElapsedMilliseconds -gt 5000) {
            throw 'Incomplete upload. Try a smaller PNG.'
        }
        $offset += $read.Result
    }
    try { $data = $utf8.GetString($body) | ConvertFrom-Json -ErrorAction Stop }
    catch { throw 'Invalid JSON request.' }
    if ($data -isnot [pscustomobject] -or -not $data.PSObject.Properties['prompt'] -or
        $data.prompt -isnot [string] -or [string]::IsNullOrWhiteSpace($data.prompt) -or
        $data.prompt.Length -gt 2000 -or $data.prompt.Contains([char]0)) {
        throw 'Enter an image prompt of 1 to 2000 characters.'
    }
    $side = if ($Backend -eq 'cuda') { 768 } else { 512 }
    $spec = @{ Prompt = $data.prompt.Trim(); Reference = $null; Width = $side; Height = $side }
    if (-not $data.PSObject.Properties['reference'] -or $null -eq $data.reference) { return $spec }
    $prefix = 'data:image/png;base64,'
    if ($data.reference -isnot [string] -or -not $data.reference.StartsWith($prefix, [StringComparison]::Ordinal)) {
        throw 'A reference must be a PNG data URL.'
    }
    try { $png = [Convert]::FromBase64String($data.reference.Substring($prefix.Length)) }
    catch { throw 'Invalid PNG data.' }
    if ($png.Length -lt 45 -or $png.Length -gt 6MB -or
        [BitConverter]::ToString($png, 0, 16) -ne '89-50-4E-47-0D-0A-1A-0A-00-00-00-0D-49-48-44-52') {
        throw 'Choose a PNG up to 6 MiB.'
    }
    $width = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png, 16))
    $height = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png, 20))
    if ($width -lt 1 -or $height -lt 1 -or $width -gt 1024 -or $height -gt 1024) {
        throw 'The reference must fit within 1024 x 1024 pixels.'
    }
    if ($Model -eq 'ideogram') {
        # The browser pads references to the latent patch grid and crops the
        # result back. Changing dimensions here would misalign that crop.
        if ([Math]::Min($width, $height) -lt 256 -or [Math]::Max($width, $height) -gt $referenceLimit -or
            $width % 32 -ne 0 -or $height % 32 -ne 0) {
            throw "Ideogram references need sides divisible by 32, from 256 to $referenceLimit pixels."
        }
        $spec.Width = $width
        $spec.Height = $height
    }
    else {
        $scale = [Math]::Min(1.0, ($referenceLimit / [Math]::Max($width, $height)))
        $spec.Width = [int][Math]::Max(64.0, (16 * [Math]::Round($width * $scale / 16)))
        $spec.Height = [int][Math]::Max(64.0, (16 * [Math]::Round($height * $scale / 16)))
    }
    $spec.Reference = $png
    return $spec
}

function Remove-WorkFiles([string]$Directory) {
    # Never recurse into a request directory. These are the only private inputs and output.
    if ([IO.Path]::GetDirectoryName($Directory) -ine $temp -or
        [IO.Path]::GetFileName($Directory) -cnotmatch '^creative-[a-f0-9]{32}$') {
        throw 'Unexpected image job directory.'
    }
    # A Windows file handle may briefly outlive the process that wrote the PNG.
    for ($attempt = 0; $attempt -lt 7; $attempt++) {
        try {
            if (-not [IO.Directory]::Exists($Directory)) { return }
            foreach ($name in @('prompt.txt','reference.png','output.png')) {
                [IO.File]::Delete((Join-Path $Directory $name))
            }
            [IO.Directory]::Delete($Directory, $false)
            return
        }
        catch {
            if ($attempt -eq 6) { throw }
            Start-Sleep -Milliseconds (50 * ($attempt + 1))
        }
    }
}

# The two pipes can report out of order. Only send fixed labels and measured
# sampling counts to the browser, never paths, user content or raw log lines.
$stages = @("Starting $modelName", 'Loading models', 'Encoding reference', 'Encoding prompt',
            'Preparing sampler', 'Sampling', 'Decoding image', 'Saving PNG')

function Set-ImageProgress($Item, [string]$Line) {
    $stage = -1
    $done = 0
    $total = 0
    if ($Line -match '^\s*\|[=> ]+\|\s*(\d{1,4})/(\d{1,4})\s+-\s+[\d.]+\s*(s/it|it/s)') {
        # Model loading also prints fraction bars, but in GB/s rather than iterations.
        $done = [int]$Matches[1]
        $total = [int]$Matches[2]
        if ($total -lt 1 -or $done -gt $total) { return }
        $stage = 5
    }
    elseif ($Line -match '^\[I\] sampling started:.*\bsteps=(\d{1,4})(?:\s|,|$)') {
        $stage = 5
        $total = [int]$Matches[1]
    }
    elseif ($Line -match '^\[I\] (vae_decode completed|save result image)') { $stage = 7 }
    elseif ($Line -match '^\[I\] sample completed') { $stage = 6 }
    elseif ($Line -match '^\[I\] encode_prompt completed') { $stage = 4 }
    elseif ($Line -match '^\[I\] (vae_encode completed|loading .* tensors from .*Qwen3-4B)') { $stage = 3 }
    elseif ($Item.HasReference -and $Line -match '^\[I\] loading .* tensors from .*flux2_ae') { $stage = 2 }
    elseif ($Line -match '^(load_backend:|\[I\] Detected model family)') { $stage = 1 }
    if ($stage -lt $Item.StageIndex) { return }
    if ($stage -eq 5 -and $Item.StageIndex -eq 5 -and $Item.Progress.ContainsKey('done')) {
        if ($total -ne $Item.Progress.total -or $done -le $Item.Progress.done) { return }
    }
    $Item.StageIndex = $stage
    $Item.Progress = @{ state = 'running'; stage = $stages[$stage] }
    if ($total -gt 0) {
        $Item.Progress.done = $done
        $Item.Progress.total = $total
    }
}

function Read-ImageProgress($Item) {
    # Non-blocking chunk reads also capture carriage-return progress bars without
    # waiting for another newline. Bound work per poll to keep cancellation responsive.
    foreach ($pipe in $Item.Pipes) {
        for ($i = 0; $i -lt 8 -and $null -ne $pipe.Pending -and $pipe.Pending.IsCompleted; $i++) {
            try {
                $count = $pipe.Pending.GetAwaiter().GetResult()
                if ($count -eq 0) { $pipe.Pending = $null; break }
                $chunk = $pipe.Tail + [string]::new($pipe.Buffer, 0, $count)
                $pipe.Pending = $pipe.Reader.ReadAsync($pipe.Buffer, 0, $pipe.Buffer.Length)
            }
            catch {
                # A pipe can close during cancellation. Exit status remains authoritative.
                $pipe.Pending = $null
                break
            }
            $lines = @($chunk -split '[\r\n]+')
            foreach ($line in $lines) {
                if ($line.Length) { Set-ImageProgress $Item ($line -replace '\x1b\[[0-9;]*[A-Za-z]', '') }
            }
            $pipe.Tail = if ($lines[-1].Length -le 512) { $lines[-1] } else { '' }
        }
    }
}

function Start-ImageJob($Spec) {
    $id = [guid]::NewGuid().ToString('N')
    $directory = Join-Path $temp ('creative-' + $id)
    $null = New-Item -ItemType Directory -Path $directory
    try {
        # The command line has only fixed switches, installation paths and bounded integers.
        [IO.File]::WriteAllText((Join-Path $directory 'prompt.txt'), $Spec.Prompt, $utf8)
        $threads = [Math]::Min(8, [Math]::Max(1, [int]([Environment]::ProcessorCount / 2)))
        $arguments = @('--diffusion-model',$paths.Diffusion,'--vae',$paths.Vae,'--llm',$paths.Encoder,
            '--prompt-file','prompt.txt','--disable-image-metadata','--cfg-scale','1.0',
            '-W',$Spec.Width,'-H',$Spec.Height,'-s','-1','-t',$threads,'-o','output.png')
        if ($Model -eq 'ideogram') {
            $arguments += @('--steps','12')
            if ($Backend -eq 'cuda') { $arguments += '--offload-to-cpu' }
        }
        else {
            $arguments += @('--steps','4','--sampling-method','euler')
            if ($Backend -eq 'cuda') { $arguments += @('--offload-to-cpu','--max-vram','6') }
        }
        if ($Spec.Reference) {
            [IO.File]::WriteAllBytes((Join-Path $directory 'reference.png'), $Spec.Reference)
            $arguments += @('-r','reference.png')
        }
        $launch = [Diagnostics.ProcessStartInfo]::new()
        $launch.FileName = $paths.Executable
        $launch.Arguments = '"' + ($arguments -join '" "') + '"'
        $launch.WorkingDirectory = $directory
        $launch.UseShellExecute = $false
        $launch.CreateNoWindow = $true
        $launch.RedirectStandardOutput = $true
        $launch.RedirectStandardError = $true
        $launch.EnvironmentVariables['TEMP'] = $temp
        $launch.EnvironmentVariables['TMP'] = $temp
        $launch.EnvironmentVariables['CUDA_CACHE_PATH'] = Join-Path $root 'cache\cuda'
        $launch.EnvironmentVariables.Remove('GGML_BACKEND_PATH')
        $worker = [Diagnostics.Process]::Start($launch)
        $script:active = @{
            Id = $id; Directory = $directory; Worker = $worker; Started = [DateTime]::UtcNow
            HasReference = ($null -ne $Spec.Reference); Pipes = @(); StageIndex = 0
            Progress = @{ state = 'running'; stage = $stages[0] }
        }
        foreach ($reader in @($worker.StandardOutput, $worker.StandardError)) {
            $buffer = [char[]]::new(4096)
            $script:active.Pipes += @{
                Reader = $reader; Buffer = $buffer; Tail = ''
                Pending = $reader.ReadAsync($buffer, 0, $buffer.Length)
            }
        }
        return $id
    }
    catch {
        if ($null -ne $script:active) { Complete-ImageJob -Cancel }
        else { Remove-WorkFiles $directory }
        throw
    }
}

function Complete-ImageJob([switch]$Cancel) {
    if ($null -eq $script:active) { return }
    $item = $script:active
    $worker = $item.Worker
    $expired = [DateTime]::UtcNow -gt $item.Started.AddMinutes(30)
    if (-not $worker.HasExited) {
        if (-not $Cancel -and -not $expired) {
            Read-ImageProgress $item
            return
        }
        try { $worker.Kill() } catch { if (-not $worker.HasExited) { throw } }
        if (-not $worker.WaitForExit(5000)) { throw 'Image process did not stop.' }
    }
    $payload = @{ state = 'failed'; error = "Image generation failed on $Backend. Check available memory and model files." }
    try {
        $output = Join-Path $item.Directory 'output.png'
        if ($Cancel) { $payload = @{ state = 'cancelled' } }
        elseif ($expired) { $payload.error = 'Image generation stopped after 30 minutes.' }
        elseif ($worker.ExitCode -eq 0 -and [IO.File]::Exists($output) -and ([IO.FileInfo]::new($output)).Length -le 8MB) {
            $image = [IO.File]::ReadAllBytes($output)
            if ($image.Length -gt 32 -and [BitConverter]::ToString($image,0,8) -eq '89-50-4E-47-0D-0A-1A-0A') {
                $payload = @{ state = 'completed'; image = 'data:image/png;base64,' + [Convert]::ToBase64String($image) }
            }
        }
    }
    finally {
        $worker.Dispose()
        $script:active = $null
        try { Remove-WorkFiles $item.Directory }
        catch { $payload = @{ state = 'failed'; error = "Could not clear private image files. Review temp\creative-$($item.Id)." } }
        $results[$item.Id] = @{ Payload = $payload; Expires = [DateTime]::UtcNow.AddMinutes(5) }
    }
}

function Invoke-ImageRequest($Context) {
    $request = $Context.Request
    $response = $Context.Response
    if (-not [Net.IPAddress]::IsLoopback($request.RemoteEndPoint.Address) -or
        -not [Net.IPAddress]::IsLoopback($request.LocalEndPoint.Address) -or
        $request.Headers['Host'] -cne "127.0.0.1:$port" -or $request.Headers['Origin'] -cne $origin) {
        return Send-Reply $response 403 @{ error = 'Use the local chat to request images.' }
    }
    $response.Headers['Access-Control-Allow-Origin'] = $origin
    $response.Headers['Access-Control-Allow-Methods'] = 'GET, POST, DELETE, OPTIONS'
    $response.Headers['Access-Control-Allow-Headers'] = 'Content-Type'
    $response.Headers['Vary'] = 'Origin'
    $method = $request.HttpMethod
    $path = $request.RawUrl
    if ($method -ceq 'OPTIONS') { return Send-Reply $response 204 $null }
    if ($method -ceq 'GET' -and $path -ceq '/status') {
        return Send-Reply $response 200 @{
            ready = $true; model = $modelName; model_id = $Model; backend = $Backend; busy = ($null -ne $active)
        }
    }
    if ($method -ceq 'POST' -and $path -ceq '/images') {
        if ($null -ne $active) { return Send-Reply $response 409 @{ error = 'An image is already being created.' } }
        try { $spec = Read-ImageRequest $request }
        catch { return Send-Reply $response 400 @{ error = $_.Exception.Message } }
        if ($chat.HasExited -or $stop.WaitOne(0)) { return Send-Reply $response 503 @{ error = 'Local chat is stopping.' } }
        if ($results.Count -ge 4) {
            $oldest = $results.Keys | Sort-Object { $results[$_].Expires } | Select-Object -First 1
            $results.Remove($oldest)
        }
        $id = Start-ImageJob $spec
        return Send-Reply $response 202 @{ id = $id }
    }
    if ($method -cin @('GET','DELETE') -and $path -cmatch '^/images/([a-f0-9]{32})$') {
        $id = $Matches[1]
        if ($null -ne $active -and $active.Id -ceq $id) {
            if ($method -ceq 'GET') { return Send-Reply $response 200 $active.Progress }
            Complete-ImageJob -Cancel
        }
        if ($results.ContainsKey($id)) {
            if ($method -ceq 'GET') { return Send-Reply $response 200 $results[$id].Payload }
            $results.Remove($id)
            return Send-Reply $response 200 @{ state = 'cancelled' }
        }
    }
    return Send-Reply $response 404 @{ error = 'Unknown or expired image request.' }
}

$registered = $false
try {
    $listener.Start()
    if ((Get-CreativeStatus -Root $root).Running) { throw 'An image service is already running in this kit.' }
    $session = @{ pid = $PID; birth = [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
                  stop = $stopName; port = $port; backend = $Backend; model = $Model }
    [IO.File]::WriteAllText($sessionFile, ($session | ConvertTo-Json -Compress), $utf8)
    $registered = $true
    $next = $listener.GetContextAsync()
    while (-not $chat.HasExited -and -not $stop.WaitOne(0)) {
        Complete-ImageJob
        foreach ($key in @($results.Keys)) {
            if ([DateTime]::UtcNow -ge $results[$key].Expires) { $results.Remove($key) }
        }
        if (-not $next.Wait(200)) { continue }
        $context = $next.Result
        try { Invoke-ImageRequest $context }
        catch {
            try { Send-Reply $context.Response 500 @{ error = 'The local image service could not complete the request.' } }
            catch { } # The client may already have disconnected.
        }
        finally { try { $context.Response.Close() } catch { } }
        $next = $listener.GetContextAsync()
    }
}
finally {
    $listener.Close()
    try { Complete-ImageJob -Cancel }
    finally {
        if ($registered) { [IO.File]::Delete($sessionFile) }
        $stop.Dispose()
        $chat.Dispose()
    }
}
