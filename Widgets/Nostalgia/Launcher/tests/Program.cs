// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Tools.Widgets;
using VibeWare.Nostalgia;

internal static class Program
{
    // Exercise the existing one-byte wire protocol without starting a desktop effect.
    private const byte Read = 1;
    private const byte Enable = 2;
    private const byte Disable = 3;

    private static async Task Main()
    {
        Check(EffectControl.CommandTimeout == TimeSpan.FromSeconds(20), "Expected a 20-second command deadline.");
        SignInChecks.SavedSwitches();
        await Task.WhenAll(SignInRestore(), StoppedDisable(), ColdStart(), LostAcknowledgement(), UnresponsiveEffect());
        Console.WriteLine("Passed: saved switch choices, sign-in restore, stopped disable, late cold start, lost acknowledgement and 20-second timeout.");
    }

    private static string Product() => "EffectSwitchCheck-" + Guid.NewGuid().ToString("N");

    private static NamedPipeServerStream OpenPipe(string product)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string name = $"VibeWare.Nostalgia.{user.User!.Value}.{process.SessionId}.{product}.v1";
        return new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    private static async Task ExpectCommand(NamedPipeServerStream pipe, byte expected, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token);
        var command = new byte[1];
        await pipe.ReadExactlyAsync(command, token);
        Check(command[0] == expected, $"Expected command {expected}, received {command[0]}.");
    }

    private static void UnexpectedStart() => throw new InvalidOperationException("Unexpected process start.");

    private static async Task SignInRestore()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        var unset = await EffectSwitch.RestoreAsync(Product(), null, () => throw new InvalidOperationException(),
            UnexpectedStart, token);
        Check(unset is null, "A new user with no saved choice should not change an effect.");
        var off = await EffectSwitch.RestoreAsync(Product(), false, () => false, UnexpectedStart, token);
        Check(off == EffectState.Off, "A saved off choice must leave a stopped effect closed.");

        string active = Product();
        var status = Reply(active, Read, EffectState.On);
        var unchanged = await EffectSwitch.RestoreAsync(active, true, () => true, UnexpectedStart, token);
        await status;
        Check(unchanged == EffectState.On, "An already active effect should only need a status check.");

        string stopped = Product();
        Task? activation = null;
        var enabled = await EffectSwitch.RestoreAsync(stopped, true, () => activation is not null, () =>
        {
            Check(activation is null, "A saved on choice should start exactly one process.");
            activation = Reply(stopped, Enable, EffectState.On);
        }, token);
        Check(activation is not null && enabled == EffectState.On, "A stopped effect should restore its saved on choice.");
        await activation!;

        string handedOver = Product();
        int processChecks = 0;
        Task? replacement = null;
        var resumed = await EffectSwitch.RestoreAsync(handedOver, true,
            () => ++processChecks == 1 || replacement is not null, () =>
            {
                Check(replacement is null, "The launcher must replace a departing startup process only once.");
                replacement = Reply(handedOver, Enable, EffectState.On);
            }, token);
        Check(processChecks >= 2 && replacement is not null && resumed == EffectState.On,
            "An independently started process that exits without a pipe must hand off to the launcher.");
        await replacement!;

        var server = DisableActiveEffect();
        var disabled = await EffectSwitch.RestoreAsync(active, false, () => true, UnexpectedStart, token);
        await server;
        Check(disabled == EffectState.Off, "An already running effect should restore its saved off choice.");

        async Task DisableActiveEffect()
        {
            await Reply(active, Read, EffectState.On);
            await Reply(active, Disable, EffectState.Off);
        }

        async Task Reply(string product, byte command, EffectState state)
        {
            using var pipe = OpenPipe(product);
            await ExpectCommand(pipe, command, token);
            await pipe.WriteAsync(new byte[] { (byte)state }, token);
        }
    }

    private static async Task StoppedDisable()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var result = await EffectSwitch.SetAsync(Product(), false, () => false, UnexpectedStart, deadline.Token);
        Check(result == EffectState.Off, "A stopped effect must disable without launching a process.");
    }

    private static async Task ColdStart()
    {
        string product = Product();
        using var deadline = new CancellationTokenSource(EffectControl.CommandTimeout);
        Task? endpoint = null;
        var result = await EffectSwitch.SetAsync(product, true, () => endpoint is not null, () =>
        {
            Check(endpoint is null, "Cold start launched a second process.");
            endpoint = RespondWhenReady();
        }, deadline.Token);
        Check(result == EffectState.On && endpoint is not null, "A late-starting effect must confirm activation.");
        await endpoint!;

        async Task RespondWhenReady()
        {
            await Task.Delay(TimeSpan.FromSeconds(11), deadline.Token);
            using var pipe = OpenPipe(product);
            await ExpectCommand(pipe, Enable, deadline.Token);
            await pipe.WriteAsync(new byte[] { (byte)EffectState.On }, deadline.Token);
        }
    }

    private static async Task LostAcknowledgement()
    {
        string product = Product();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var server = DropReplyAndServeStatus();
        var result = await EffectSwitch.SetAsync(product, true, () => true, UnexpectedStart, deadline.Token);
        await server;
        Check(result == EffectState.On, "The switch must confirm the effect state by reading it after a lost reply.");

        async Task DropReplyAndServeStatus()
        {
            using (var command = OpenPipe(product))
                await ExpectCommand(command, Enable, deadline.Token);
            using var confirmation = OpenPipe(product);
            await ExpectCommand(confirmation, Read, deadline.Token);
            await confirmation.WriteAsync(new byte[] { (byte)EffectState.On }, deadline.Token);
        }
    }

    private static async Task UnresponsiveEffect()
    {
        string product = Product();
        using var pipe = OpenPipe(product);
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var received = ExpectCommand(pipe, Enable, guard.Token);
        using var deadline = new CancellationTokenSource(EffectControl.CommandTimeout);
        var elapsed = Stopwatch.StartNew();
        try
        {
            await EffectSwitch.SetAsync(product, true, () => true, UnexpectedStart, deadline.Token).WaitAsync(guard.Token);
            throw new InvalidOperationException("Expected the unresponsive effect to time out.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !guard.IsCancellationRequested)
        {
            Check(elapsed.Elapsed >= EffectControl.CommandTimeout - TimeSpan.FromMilliseconds(100), "Deadline fired early.");
        }
        await received;
        Check(await pipe.ReadAsync(new byte[1], guard.Token) == 0, "The client must close its pipe at the deadline.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
