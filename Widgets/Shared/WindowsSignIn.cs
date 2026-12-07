using System;
using System.IO;
using Microsoft.Win32;

namespace Tools.Widgets;

public sealed class WindowsSignIn(string valueName, string? executablePath = null, string startArgument = WindowsSignIn.StartArgument)
{
    public const string StartArgument = "--start-with-windows";
    public const string RemoveArgument = "--remove-windows-startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public (bool Enabled, bool Blocked) Read()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        using var approval = Registry.CurrentUser.OpenSubKey(ApprovalKey);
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
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (run.GetValue(valueName) is not null && !Owns(run))
            throw new InvalidOperationException("A different installation holds this startup entry.");
        run.SetValue(valueName, command, RegistryValueKind.String);
    }

    public void Remove()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (run is not null && Owns(run)) run.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private bool Owns(RegistryKey? run) =>
        run?.GetValue(valueName) is string value &&
        string.Equals(value, Command(), StringComparison.OrdinalIgnoreCase);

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
