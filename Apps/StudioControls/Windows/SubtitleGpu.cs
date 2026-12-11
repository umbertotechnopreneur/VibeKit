using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VibeKit.StudioControls.Windows;

// GGML accepts a raw vkEnumeratePhysicalDevices index in GGML_VK_VISIBLE_DEVICES.
// A Windows adapter index is not interchangeable with this index on hybrid systems.
internal sealed class SubtitleGpu(string accelerator)
{
    internal const string Error = "The selected GPU backend could not run. Check the graphics driver and selected hardware.";
    private bool initialized;
    private bool failed;

    internal static bool Available(string accelerator)
    {
        if (accelerator is "amd" or "intel")
        {
            try { _ = VulkanVendorIndex(accelerator == "amd" ? 0x1002u : 0x8086u); return true; }
            catch (Exception error) when (error is SubtitleExtractionException or DllNotFoundException
                or EntryPointNotFoundException or BadImageFormatException) { return false; }
        }
        if (accelerator != "cuda") return true;
        if (!NativeLibrary.TryLoad("nvcuda.dll", out var driver)) return false;
        NativeLibrary.Free(driver);
        return true;
    }

    internal void Configure(ProcessStartInfo start)
    {
        if (accelerator is "amd" or "intel")
        {
            try
            {
                int adapter = VulkanVendorIndex(accelerator == "amd" ? 0x1002u : 0x8086u);
                start.Environment["GGML_VK_VISIBLE_DEVICES"] = adapter.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { throw new SubtitleExtractionException(Error); }
        }
    }

    internal async Task ReadStatusAsync(Process process)
    {
        string expected = accelerator == "cuda" ? "CUDA" : "Vulkan";
        string? line;
        while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
        {
            // The CLI can succeed after falling back to CPU. Check its positive initialization marker
            // and reject a failed initialization even if an SRT was created. Never retain CLI output.
            if (!line.StartsWith("whisper_backend_init_gpu: ", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(line, "^whisper_backend_init_gpu: using " + expected + @"\d+ backend$")) initialized = true;
            if (line.Contains("failed to initialize", StringComparison.Ordinal) || line.EndsWith("no GPU found", StringComparison.Ordinal))
            {
                failed = true;
                // Whisper would now process the entire recording on CPU. End the child immediately.
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* The child has already exited. */ }
                catch (System.ComponentModel.Win32Exception e) { Diagnostics.Record("subtitles.gpu.stop", e); }
            }
        }
    }

    internal void RequireSuccess()
    {
        if (!initialized || failed) throw new SubtitleExtractionException(Error);
    }

    private static unsafe int VulkanVendorIndex(uint vendor)
    {
        // Vulkan 1.2 matches the minimum API used by the bundled cross-vendor backend.
        var app = new ApplicationInfo { ApiVersion = (1u << 22) | (2u << 12) };
        var info = new InstanceInfo { Type = 1, Application = (nint)(&app) };
        if (vkCreateInstance(in info, 0, out nint instance) != 0) throw new SubtitleExtractionException(Error);
        try
        {
            uint count = 0;
            if (vkEnumeratePhysicalDevices(instance, ref count, null) != 0 || count == 0 || count > 128)
                throw new SubtitleExtractionException(Error);
            nint* devices = stackalloc nint[(int)count];
            if (vkEnumeratePhysicalDevices(instance, ref count, devices) != 0) throw new SubtitleExtractionException(Error);
            int integrated = -1;
            for (int i = 0; i < count; i++)
            {
                vkGetPhysicalDeviceProperties(devices[i], out var properties);
                if (properties.Vendor != vendor || properties.ApiVersion < app.ApiVersion) continue;
                if (properties.DeviceType == 2) return i;
                if (properties.DeviceType == 1 && integrated < 0) integrated = i;
            }
            if (integrated >= 0) return integrated;
            throw new SubtitleExtractionException(Error);
        }
        finally { vkDestroyInstance(instance, 0); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public uint Type; public nint Next, ApplicationName; public uint ApplicationVersion;
        public nint EngineName; public uint EngineVersion, ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceInfo
    {
        public uint Type; public nint Next; public uint Flags; public nint Application;
        public uint LayerCount; public nint Layers; public uint ExtensionCount; public nint Extensions;
    }

    // The Vulkan 1.0 ABI fixes VkPhysicalDeviceProperties, including limits and sparseProperties.
    // Reserve the whole native structure and read only the scalar fields used for adapter selection.
    [StructLayout(LayoutKind.Explicit, Size = 1024)]
    private struct DeviceProperties
    {
        [FieldOffset(0)] public uint ApiVersion;
        [FieldOffset(8)] public uint Vendor;
        [FieldOffset(16)] public uint DeviceType;
    }

    [DllImport("vulkan-1.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkCreateInstance(in InstanceInfo info, nint allocator, out nint instance);
    [DllImport("vulkan-1.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern unsafe int vkEnumeratePhysicalDevices(nint instance, ref uint count, nint* devices);
    [DllImport("vulkan-1.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkGetPhysicalDeviceProperties(nint device, out DeviceProperties properties);
    [DllImport("vulkan-1.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkDestroyInstance(nint instance, nint allocator);
}
