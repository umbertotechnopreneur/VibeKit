using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace PortableLocalChat;

internal sealed record ImageMemoryBudget(
    string Source, int? MaxVramGiB, int? FreeMiB, int? TotalMiB, int? ReserveMiB,
    long? RamFreeMiB, long? RamTotalMiB, long? CommitFreeMiB, int? AutoMaxSide,
    string? Reason, string? BlockReason)
{
    private const int GiB = 1024;
    private const int MaxWeightBudgetGiB = 6;

    public static long ModelWeightMiB(CreativeModelFiles model)
    {
        var total = model.Required.Where(file => file != model.Executable)
            .Sum(file => file.ExpectedBytes ?? new FileInfo(file.Path).Length);
        return (total + 1024 * 1024 - 1) / (1024 * 1024);
    }

    public static async Task<ImageMemoryBudget> ReadAsync(
        string backend, string modelId, long weightMiB, CancellationToken token)
    {
        bool cuda = backend == "cuda";
        bool sdxl = modelId == "sdxl";
        var gpu = cuda ? await ReadGpuAsync(token) : null;
        var ram = WindowsMemoryHeadroom.Read();
        string source = !cuda ? "cpu" : gpu is null ? "fallback" : "nvidia-smi";
        string? limitReason = null;
        string? blockReason = null;
        int? lastReserve = null;

        // Resolution changes the activation workspace, while the weight budget
        // controls the division of model weights between system RAM and CUDA.
        var candidates = !cuda ? new[] { 512 }
            : !sdxl ? new[] { 1024 }
            : gpu is null || ram is null ? new[] { 512 }
            : new[] { 1024, 768, 512 };
        foreach (int side in candidates)
        {
            int? reserve = gpu is null ? null : side switch { 1024 => 1536, 768 => 1280, _ => 1024 };
            lastReserve = reserve;
            int? cap = !cuda ? null : gpu is null ? 3
                : Math.Clamp((gpu.Value.FreeMiB - reserve!.Value) / GiB, 0, MaxWeightBudgetGiB);
            int requiredGpuMiB = sdxl ? side switch { 1024 => 5 * GiB, 768 => 4 * GiB, _ => 3 * GiB } : 0;
            if (gpu is { } liveGpu && (cap < 2 || liveGpu.FreeMiB < requiredGpuMiB))
            {
                blockReason = "Too little free GPU memory for the image model. Close another GPU workload or choose the CPU runtime.";
                limitReason = "Available GPU memory";
                continue;
            }

            long estimatedHostMiB = Math.Max(GiB, weightMiB - (cap ?? 0) * GiB)
                + (side == 512 ? 1536 : 2048) + 2048;
            if (ram is { } liveRam &&
                (liveRam.FreeMiB < estimatedHostMiB || liveRam.CommitFreeMiB < estimatedHostMiB))
            {
                blockReason = $"Too little system memory for model offload. Free RAM or Windows commit space and retry (estimated need: {estimatedHostMiB} MiB).";
                limitReason = "Available system memory";
                continue;
            }

            int? autoMaxSide = sdxl ? side : null;
            string? reason = sdxl && side < 1024
                ? !cuda ? "CPU runtime"
                    : gpu is null ? "GPU telemetry unavailable"
                    : ram is null ? "System memory telemetry unavailable"
                    : limitReason
                : null;
            return Snapshot(cap, reserve, autoMaxSide, reason, null);
        }

        return Snapshot(cuda ? 0 : null, lastReserve, null, null, blockReason);

        ImageMemoryBudget Snapshot(int? cap, int? reserve, int? size, string? reason, string? blocked) =>
            new(source, cap, gpu?.FreeMiB, gpu?.TotalMiB, reserve,
                ram?.FreeMiB, ram?.TotalMiB, ram?.CommitFreeMiB, size, reason, blocked);
    }

    internal readonly record struct GpuHeadroom(int FreeMiB, int TotalMiB);

    internal static async Task<GpuHeadroom?> ReadGpuAsync(CancellationToken token)
    {
        var executable = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(executable))
            executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        if (!File.Exists(executable)) return null;

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        info.Environment.Remove("HF_TOKEN");
        ServerRuntime.AddArguments(info, "--query-gpu=memory.free,memory.total", "--format=csv,noheader,nounits");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            using var process = Process.Start(info);
            if (process is null) return null;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                // A hung driver must not stall the companion's HTTP listener.
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
                if (process.ExitCode != 0) return null;
                GpuHeadroom? mostConstrained = null;
                foreach (var row in (await output).Split('\n',
                             StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var fields = row.Split(',', StringSplitOptions.TrimEntries);
                    if (fields.Length != 2
                        || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var free)
                        || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var total)
                        || total <= 0 || free > total)
                        return null;
                    // Without a shared adapter selection, budget for the card with the smallest available memory.
                    if (mostConstrained is null || free < mostConstrained.Value.FreeMiB)
                        mostConstrained = new(free, total);
                }
                return mostConstrained;
            }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception
                                     or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}

internal readonly record struct WindowsMemoryHeadroom(long FreeMiB, long TotalMiB, long CommitFreeMiB)
{
    public static WindowsMemoryHeadroom? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status)) return null;
        return new WindowsMemoryHeadroom(ToMiB(status.AvailablePhysical), ToMiB(status.TotalPhysical),
            ToMiB(status.AvailableCommit));
    }

    private static long ToMiB(ulong bytes) => (long)(bytes / (1024 * 1024));

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalCommit;
        public ulong AvailableCommit;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}
