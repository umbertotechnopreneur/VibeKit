using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PortableLocalChat;

// Windows ends the image process tree if the worker exits before normal cancellation finishes.
internal sealed class ImageProcessJob : IDisposable
{
    private readonly SafeFileHandle handle;

    private ImageProcessJob(SafeFileHandle handle) => this.handle = handle;

    public static ImageProcessJob Create()
    {
        const int extendedLimitInformation = 9;
        const uint killOnClose = 0x2000;
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception();
            handle.Dispose();
            throw error;
        }

        var limits = new ExtendedLimits();
        limits.Basic.LimitFlags = killOnClose;
        if (SetInformationJobObject(handle, extendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
            return new ImageProcessJob(handle);

        var configurationError = new Win32Exception();
        handle.Dispose();
        throw configurationError;
    }

    public void Attach(Process process)
    {
        if (AssignProcessToJobObject(handle, process.SafeHandle)) return;
        var error = new Win32Exception();
        if (!process.HasExited) throw error;
    }

    public void Dispose() => handle.Dispose();

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeFileHandle job, int informationClass, ref ExtendedLimits information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessUserTime, JobUserTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations;
        public ulong ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
}
