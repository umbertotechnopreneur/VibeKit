using System;
using System.IO;
using Microsoft.Win32;

namespace Tools.Widgets;

public sealed class WindowsSignIn(string valueName, string? executablePath = null,
    string startArgument = WindowsSignIn.StartArgument, string? predecessorExecutableName = null)
{
    public const string StartArgument = "--start-with-windows";
    public const string RemoveArgument = "--remove-windows-startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private readonly string runKey = RunKey;
    private readonly string approvalKey = ApprovalKey;

    internal WindowsSignIn(string valueName, string executablePath, string predecessorExecutableName,
        string runKey, string approvalKey)
        : this(valueName, executablePath, StartArgument, predecessorExecutableName)
    {
        this.runKey = runKey;
        this.approvalKey = approvalKey;
    }

    public (bool Enabled, bool Blocked) Read()
    {
        using var run = Registry.CurrentUser.OpenSubKey(runKey);
        using var approval = Registry.CurrentUser.OpenSubKey(approvalKey);
        var approvalBytes = approval?.GetValue(valueName) as byte[];
        bool blocked = approvalBytes is { Length: > 0 } && (approvalBytes[0] & 1) != 0;
        return (Owns(run) && !blocked, blocked);
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            Remove();
            return;
        }
        if (Read().Blocked) return;
        string command = Command();
        using var run = Registry.CurrentUser.CreateSubKey(runKey);
        var existing = run.GetValue(valueName);
        if (existing is not null && !Owns(run) && !IsOrphanedPredecessor(existing))
            throw new InvalidOperationException("A different installation holds this startup entry.");
        run.SetValue(valueName, command, RegistryValueKind.String);
    }

    public void Remove()
    {
        using var run = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
        if (run is not null && Owns(run)) run.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private bool Owns(RegistryKey? run) =>
        run?.GetValue(valueName) is string value &&
        string.Equals(value, Command(), StringComparison.OrdinalIgnoreCase);

    private bool IsOrphanedPredecessor(object existing)
    {
        if (predecessorExecutableName is null || existing is not string command) return false;
        string? directory = Path.GetDirectoryName(executablePath ?? Environment.ProcessPath);
        if (string.IsNullOrEmpty(directory)) return false;
        var predecessor = Path.Combine(directory, predecessorExecutableName);
        return string.Equals(command, $"\"{predecessor}\" {startArgument}", StringComparison.OrdinalIgnoreCase)
            && !File.Exists(predecessor);
    }

    private string Command()
    {
        string? executable = executablePath ?? Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) || Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The Windows application executable is required.");
        string command = $"\"{executable}\" {startArgument}";
        if (command.Length > 260)
            throw new InvalidOperationException("The installation path is too long to register with Windows Startup Apps.");
        return command;
    }
}
