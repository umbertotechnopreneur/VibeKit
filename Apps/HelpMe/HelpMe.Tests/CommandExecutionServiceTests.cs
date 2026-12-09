// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; added this header on 2026-10-10.
 * Human guidance: Umberto Giacobbi; requested VibeWare branding.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */


using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Tests;

/// <summary>Verifies command execution service behavior.</summary>
public sealed class CommandExecutionServiceTests
{

    #region Fields

    private static readonly TimeSpan ProcessDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaximumReturnTime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WatchdogDeadline = TimeSpan.FromSeconds(45);

    #endregion

    #region Methods

    /// <summary>Publishes partial stdout and stderr before exit and returns evidence when only the command is stopped.</summary>
    [Fact]
    public async Task ExecuteAsync_LiveOutput_StopReturnsPartialEvidence()
    {
        using var watchdog = new CancellationTokenSource(WatchdogDeadline);
        using var stop = new CancellationTokenSource();
        var stdout = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderr = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = Approve("[Console]::Out.Write('early-out'); [Console]::Out.Flush(); [Console]::Error.Write('early-err'); [Console]::Error.Flush(); Start-Sleep -Seconds 30");
        var running = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance).ExecuteAsync(
            command, Timeout.InfiniteTimeSpan, watchdog.Token, update =>
            {
                var text = string.Concat(update.Spans.Select(span => span.Text));
                if (text.Contains("early-out", StringComparison.Ordinal)) stdout.TrySetResult();
                if (text.Contains("early-err", StringComparison.Ordinal)) stderr.TrySetResult();
            }, stop.Token);
        try
        {
            await Task.WhenAll(stdout.Task, stderr.Task).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(running.IsCompleted);
        }
        finally
        {
            await stop.CancelAsync();
        }
        var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Cancelled);
        Assert.True(result.OutputWasStreamed);
        Assert.False(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.Contains("early-out", result.StandardOutput);
        Assert.Contains("early-err", result.StandardError);
        Assert.False(watchdog.IsCancellationRequested);
    }

    /// <summary>Answers two prompts on different output streams, then observes exit with the input channel still open.</summary>
    [Fact]
    public async Task ExecuteAsync_LiveInput_AnswersRunningProcess()
    {
        const string script = "[Console]::Out.Write('first?'); [Console]::Out.Flush(); $a=[Console]::ReadLine();" +
            "[Console]::Error.Write('second?'); [Console]::Error.Flush(); $b=[Console]::ReadLine();" +
            "[Console]::Out.WriteLine($a + '-' + $b)";
        var command = ApprovedCommand.Create(script, CommandRiskAssessmentService.AssessLocally(script, "en", CommandShell.PowerShell),
            liveInput: true);
        var writer = command.StandardInput!.Writer;
        var first = false;
        var second = false;
        using var watchdog = new CancellationTokenSource(WatchdogDeadline);
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);
        var result = await service.ExecuteAsync(command, ProcessDeadline, watchdog.Token, update =>
        {
            var value = string.Concat(update.Spans.Select(span => span.Text));
            if (!first && !update.IsError && value.Contains("first?", StringComparison.Ordinal))
                first = writer.TryWrite("one\n");
            if (!second && update.IsError && value.Contains("second?", StringComparison.Ordinal))
                second = writer.TryWrite("two\n");
        });

        Assert.True(first && second);
        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("one-two", result.StandardOutput);
        Assert.Contains("second?", result.StandardError);
    }

    /// <summary>Stops execution if the live renderer fails instead of leaving a blocked child behind.</summary>
    [Fact]
    public async Task ExecuteAsync_OutputCallbackFails_StopsAndPropagatesFailure()
    {
        using var watchdog = new CancellationTokenSource(WatchdogDeadline);
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(
            Approve("[Console]::Out.WriteLine('start'); [Console]::Out.Flush(); Start-Sleep -Seconds 30"),
            Timeout.InfiniteTimeSpan, watchdog.Token, _ => throw new IOException("Synthetic display failure"))
            .WaitAsync(TimeSpan.FromSeconds(15)));
    }

    /// <summary>Large source transport preserves multiline text, Unicode, and explicit or implicit command exit behavior.</summary>
    [Theory]
    [InlineData("[Console]::WriteLine('Tiếng Việt'); exit 7", 7)]
    [InlineData("throw 'Synthetic failure'", 1)]
    [InlineData("Write-Error 'Synthetic error'; 'done'", 0)]
    [InlineData("[Console]::WriteLine('Tiếng Việt')", 0)]
    public async Task ExecuteAsync_LargeSource_PreservesSemantics(string source, int expectedExitCode)
    {
        var command = "#" + new string('x', 40_000) + "\n" + source;
        var result = await new CommandExecutionService(NullLogger<CommandExecutionService>.Instance)
            .ExecuteAsync(Approve(command), TimeSpan.FromSeconds(15), default);
        Assert.Equal(expectedExitCode, result.ExitCode);
        Assert.Equal(command, result.Command);
        if (source.Contains("Tiếng Việt", StringComparison.Ordinal))
        {
            Assert.Equal("Tiếng Việt", result.StandardOutput);
        }
    }

    /// <summary>The shared helper runner bounds both output streams and honors cancellation before process startup.</summary>
    [Fact]
    public async Task SharedRunner_BoundsBothStreams_AndRejectsPrecancelledStart()
    {
        var startInfo = new ProcessStartInfo("pwsh");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "[Console]::Write(('x' * 40000)); [Console]::Error.Write(('y' * 40000))" })
        {
            startInfo.ArgumentList.Add(argument);
        }
        var result = await BoundedProcessRunner.RunAsync(startInfo, "Synthetic helper", TimeSpan.FromSeconds(15), default);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.OutputTruncated);
        Assert.InRange(result.StandardOutput.Length, 1, 32768);
        Assert.InRange(result.StandardError.Length, 1, 32768);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BoundedProcessRunner.RunAsync(
            new ProcessStartInfo("synthetic-executable-that-does-not-exist"), "No start", TimeSpan.FromSeconds(1), new CancellationToken(true)));
    }

    /// <summary>Verifies command children receive neither supported OpenAI variable and retain unrelated variables.</summary>
    [Fact]
    public async Task SharedRunner_StripsBothOpenAiVariables()
    {
        var startInfo = new ProcessStartInfo("pwsh");
        startInfo.Environment["OPENAI_API_KEY"] = "fixture";
        startInfo.Environment["OPENAI_ADMIN_KEY"] = "fixture";
        startInfo.Environment["HM_CHILD_FIXTURE"] = "preserved";
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add("if ((Test-Path Env:OPENAI_API_KEY) -or (Test-Path Env:OPENAI_ADMIN_KEY)) { exit 1 }; $env:HM_CHILD_FIXTURE");

        var result = await BoundedProcessRunner.RunAsync(startInfo, "Synthetic environment check", ProcessDeadline, default);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("preserved", result.StandardOutput);
    }

    /// <summary>Verifies a still-running process is terminated at its deadline while retaining output already received.</summary>
    [Fact]
    public async Task ExecuteAsync_ParentStillRunning_TimesOutWithPartialOutput()
    {
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);
        using var watchdog = new CancellationTokenSource(WatchdogDeadline);

        var result = await service.ExecuteAsync(Approve("[Console]::Out.WriteLine('started'); [Console]::Out.Flush(); [Threading.Thread]::Sleep(30000)"),
            ProcessDeadline, watchdog.Token);

        Assert.True(result.TimedOut);
        Assert.Contains("started", result.StandardOutput, StringComparison.Ordinal);
        Assert.Null(result.ExitCode);
        Assert.True(result.ElapsedMilliseconds < MaximumReturnTime.TotalMilliseconds, result.ElapsedMilliseconds.ToString());
    }

    /// <summary>Verifies external cancellation is propagated instead of returning a misleading command timeout.</summary>
    [Fact]
    public async Task ExecuteAsync_CallerCancels_PropagatesCancellation()
    {
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(Approve("Start-Sleep -Seconds 10"),
            TimeSpan.FromSeconds(10), cancellation.Token));
    }

    /// <summary>Verifies inherited output pipes cannot extend a command deadline after its parent has exited.</summary>
    [Fact]
    public async Task ExecuteAsync_DescendantHoldsOutput_DeadlineBoundsStreamDrain()
    {
        const string command = """
            $child = [Diagnostics.ProcessStartInfo]::new()
            $child.FileName = [Environment]::ProcessPath
            $child.UseShellExecute = $false
            $child.CreateNoWindow = $true
            $child.ArgumentList.Add('-NoProfile')
            $child.ArgumentList.Add('-NonInteractive')
            $child.ArgumentList.Add('-Command')
            $child.ArgumentList.Add('[Threading.Thread]::Sleep(30000)')
            $started = [Diagnostics.Process]::Start($child)
            [Console]::Out.WriteLine("child-id=$($started.Id)")
            [Console]::Out.WriteLine('parent-finished')
            [Console]::Out.Flush()
            """;
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);
        using var watchdog = new CancellationTokenSource(WatchdogDeadline);
        var stopwatch = Stopwatch.StartNew();

        // Allow cold CI startup while keeping the return bound below the child's independent 30-second lifetime.
        var result = await service.ExecuteAsync(Approve(command), ProcessDeadline, watchdog.Token);

        try
        {
            Assert.True(result.TimedOut);
            Assert.True(result.OutputTruncated);
            Assert.Null(result.ExitCode);
            Assert.Contains("parent-finished", result.StandardOutput, StringComparison.Ordinal);
            Assert.True(stopwatch.Elapsed < MaximumReturnTime, stopwatch.Elapsed.ToString());
            if (OperatingSystem.IsLinux())
            {
                var pidLine = Assert.Single(result.StandardOutput.Split('\n'), line => line.StartsWith("child-id=", StringComparison.Ordinal));
                var childId = int.Parse(pidLine[9..], System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(SpinWait.SpinUntil(() => HasStoppedOnLinux(childId), TimeSpan.FromSeconds(2)),
                    "The descendant still ran after the shell exited and its deadline expired.");
            }
        }
        finally
        {
            var pidLine = result.StandardOutput.Split('\n').FirstOrDefault(line => line.StartsWith("child-id=", StringComparison.Ordinal));
            if (pidLine is not null && int.TryParse(pidLine[9..], out var childId))
            {
                StopFixtureChild(childId);
            }
        }
    }

    /// <summary>Verifies the normal successful path captures both streams and retains the process exit code.</summary>
    [Fact]
    public async Task ExecuteAsync_ShortCommand_PreservesOutputAndExitCode()
    {
        var service = new CommandExecutionService(NullLogger<CommandExecutionService>.Instance);

        var result = await service.ExecuteAsync(Approve("[Console]::WriteLine('synthetic-out'); [Console]::Error.WriteLine('synthetic-error'); exit 7"),
            TimeSpan.FromSeconds(10), default);

        Assert.False(result.TimedOut);
        Assert.False(result.OutputTruncated);
        Assert.Equal(7, result.ExitCode);
        Assert.Equal("synthetic-out", result.StandardOutput);
        Assert.Equal("synthetic-error", result.StandardError);
    }

    #endregion

    #region Implementation

    /// <summary>Creates the test-only authorization capability for the exact safe fixture command.</summary>
    private static ApprovedCommand Approve(string command) => ApprovedCommand.Create(command,
        CommandRiskAssessmentService.AssessLocally(command, "en", CommandShell.PowerShell));

    /// <summary>Accepts a terminated descendant even while its system reaper still owns the zombie.</summary>
    private static bool HasStoppedOnLinux(int pid)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            return stat[stat.LastIndexOf(')') + 2] is 'Z' or 'X';
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }

    /// <summary>Stops only the synthetic sleeping child whose identifier was returned by this fixture.</summary>
    private static void StopFixtureChild(int childId)
    {
        try
        {
            using var child = Process.GetProcessById(childId);
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5_000);
        }
        catch (ArgumentException)
        {
            // The synthetic sleeper already finished before cleanup.
        }
        catch (InvalidOperationException)
        {
            // The synthetic sleeper exited while cleanup inspected it.
        }
    }

    #endregion
}
