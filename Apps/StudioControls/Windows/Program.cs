using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace VibeKit.StudioControls.Windows;

public static class Program
{
    internal static VibeWare.MemoryProtection.ProcessMemoryWatchdog? MemoryWatchdog { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--lenna"])
        {
            var output = GetStdHandle(-11);
            if ((output == 0 || output == -1) && !AttachConsole(uint.MaxValue)) return 1;

            return VibeKit.Terminal.LennaConsole.Run();
        }

        if (args.SequenceEqual(new[] { "--verify" })) return WindowsVerification.Run();
        bool exportPreviews = args.SequenceEqual(new[] { "--ui-smoke", "--timer-previews" });
        bool smokeRequested = exportPreviews || args.SequenceEqual(new[] { "--ui-smoke" });
        bool cli = args.Length > 0 && !smokeRequested;
        try
        {
            if (smokeRequested) UiSmoke.Prepare(exportPreviews);
            if (args.SequenceEqual(new[] { "--help" }))
            {
                Console.WriteLine(DemoCommand.Usage);
                Console.WriteLine("StudioControls.Windows.exe --lenna  Show the Lenna calibration image.");
                return 0;
            }
            string? offlineRoot = null;
            var command = cli ? DemoCommand.Parse(args, out offlineRoot) : null;
            if (offlineRoot is not null) LocalSettings.VerificationDirectory = offlineRoot;
            Diagnostics.Initialize();
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("The current Windows user could not be identified.");
            string instanceName = @"Local\VibeKit.StudioControls." + user + (smokeRequested ? ".smoke." + Guid.NewGuid().ToString("N") : "");
            string pipeName = "VibeKit.StudioControls.Demo." + user + "." + System.Diagnostics.Process.GetCurrentProcess().SessionId;
            if (offlineRoot is not null)
                instanceName += "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(offlineRoot.ToUpperInvariant())));
            using var instance = new Mutex(true, instanceName, out bool firstInstance);
            if (command is not null)
            {
                if (offlineRoot is not null && !firstInstance) throw new IOException("Another command is using this demo library.");
                var result = (firstInstance ? command.RunHeadlessAsync(offlineRoot is not null) :
                    DemoCommandPipe.SendAsync(pipeName, command)).GetAwaiter().GetResult();
                Console.WriteLine(result.Message);
                return result.ExitCode;
            }
            if (!firstInstance) return 0;
            SetCurrentProcessExplicitAppUserModelID("biz.umbertogiacobbi.StudioControls");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Dispatching.DispatcherQueue? dispatcher = null;
            using var memoryWatchdog = new VibeWare.MemoryProtection.ProcessMemoryWatchdog(
                "Studio Controls", Diagnostics.DirectoryPath, 1_000_000_000,
                () => Volatile.Read(ref dispatcher)?.TryEnqueue(() => ((App)Application.Current).RequestMemoryShutdown()),
                showWindowsNotice: true);
            MemoryWatchdog = memoryWatchdog;
            Application.Start(initialization =>
            {
                var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(
                    new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                        queue));
                _ = new App(smokeRequested ? null : pipeName);
                Volatile.Write(ref dispatcher, queue);
            });
            return !smokeRequested || UiSmoke.Passed ? 0 : 1;
        }
        catch (Exception error)
        {
            Diagnostics.Record("startup", error);
            if (cli) Console.Error.WriteLine(error.Message);
            else if (smokeRequested) UiSmoke.Fail(error);
            else MessageBox(0, "Studio Controls could not start. Diagnostic logs are in " + Diagnostics.DirectoryPath,
                    "Studio Controls", 0x10);
            return 1;
        }
        finally
        {
            MemoryWatchdog = null;
            VibeKit.StudioControls.Core.StudioLog.Close();
            if (smokeRequested) UiSmoke.Cleanup();
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);
}
