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


using System.Threading.Channels;
using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Shows live simple output without allowing child processes to address the surrounding terminal.</summary>
internal sealed class TerminalCommandOutput : ICommandOutputSession
{

    #region Fields

    private readonly IAnsiConsole _console;
    private readonly ILocalizationService _text;
    private readonly InlineCommandOutput? _inline;
    private readonly TimeSpan _silenceNoticeInterval;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeProvider _clock;
    private readonly long _started;
    private CommandRunState _state = CommandRunState.Running;
    private readonly object _gate = new();
    private readonly Task _monitor;
    private string _rendered = "";
    private bool? _stream;
    private bool? _labelledStream;
    private int _renderWidth;
    private long? _lastOutput;
    private long _lastNotice;
    private bool _disposed;
    private const int ReplyLimit = 16_384;
    private readonly ChannelWriter<string>? _input;
    private readonly TerminalInputReader? _reader;
    private readonly TerminalPasteScope? _paste;
    private readonly bool _canRedraw;
    private ChatInputBuffer _draft = new(ReplyLimit);
    private bool _inputClosed;
    private bool _detached;
    private int _transientCells;
    private bool _inlineDirty;
    private string? _inlineInputNotice;
    private (int Width, int Height, long Tick)? _inlineFrame;

    #endregion

    #region Initialization

    /// <summary>Starts a command-owned output region and a bounded keyboard/status polling loop.</summary>
    /// <param name="console">The terminal receiving live output.</param>
    /// <param name="text">Localized status messages.</param>
    /// <param name="silenceNoticeInterval">Delay before a status notice when the child has no new output.</param>
    /// <param name="clock">Clock used to measure elapsed time.</param>
    /// <param name="input">The live input channel for this execution.</param>
    /// <param name="inline">The inline output area shared with the command review.</param>
    internal TerminalCommandOutput(IAnsiConsole console, ILocalizationService text, TimeSpan silenceNoticeInterval,
        TimeProvider? clock = null, ChannelWriter<string>? input = null, InlineCommandOutput? inline = null)
    {
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
        _lastNotice = _started;
        _console = console;
        _text = text;
        _input = input;
        _inline = inline;
        _canRedraw = console.Profile.Capabilities.Interactive && console.Profile.Capabilities.Ansi && console.Profile.Out.IsTerminal;
        _silenceNoticeInterval = _canRedraw ? TimeSpan.FromSeconds(1) : silenceNoticeInterval;
        if (_inline is null)
        {
            TerminalTheme.WriteRule(_console, text.Text("Command.Running"), TerminalTheme.Info);

            if (console.Profile.Capabilities.Interactive)
                _console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(text.Text(input is null ? "Command.LiveKeys" : "Command.StdinInstructions"))}[/]");

            _console.WriteLine();
        }
        if (input is not null)
        {
            _paste = new TerminalPasteScope(console);
            if (!_paste.Enabled)
            {
                _paste.Dispose();
                throw new InvalidOperationException(text.Text("Chat.PasteUnavailable"));
            }
            _reader = new TerminalInputReader(console.Input, ReplyLimit, win32Encoding: OperatingSystem.IsWindows());
        }
        if (_inline is not null)
        {
            try { PaintInline(_started); }
            catch
            {
                _paste?.Dispose();
                _shutdown.Dispose();
                _stop.Dispose();
                throw;
            }
        }
        _monitor = Task.WhenAll(MonitorSilenceAsync(), Task.Run(MonitorInputAsync));
    }

    #endregion

    #region Properties

    public CancellationToken StopToken => _stop.Token;

    public bool InputWasSent { get; private set; }
    public bool RetainsStreamedOutput => _inline is null;

    #endregion

    #region Methods

    /// <summary>Appends new text or redraws only a simple line owned by this command.</summary>
    /// <param name="update">Normalized spans containing no terminal control characters.</param>
    public void Write(CommandOutputUpdate update)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_inline is not null)
            {
                _inline.Write(update);
                _lastOutput = _clock.GetTimestamp();
                _inlineDirty = true;
                return;
            }
            ClearTransient();

            var plain = string.Concat(update.Spans.Select(span => span.Text));
            var skip = 0;

            if (_stream == update.IsError && plain.StartsWith(_rendered, StringComparison.Ordinal))
            {
                skip = _rendered.Length;
            }
            else if (_stream.HasValue && !_detached)
            {
                if (_stream == update.IsError && CanRewrite())
                {
                    // These fixed controls only erase our current physical row; child escape bytes never reach the console.
                    _console.Profile.Out.Writer.Write("\r\u001b[2K");
                }
                else _console.WriteLine();
            }

            if (_labelledStream != update.IsError)
            {
                var streamName = update.IsError ? "STDERR" : "STDOUT";
                var streamColor = update.IsError ? TerminalTheme.Warning : TerminalTheme.Info;
                _console.MarkupLine($"[bold {streamColor}]{streamName}[/]");
                _labelledStream = update.IsError;
            }

            if (_detached && skip == plain.Length && _stream == update.IsError)
            {
                if (update.CompleteLine) FinishLine();
                return;
            }
            _detached = false;
            var rendered = new Paragraph();

            foreach (var span in update.Spans)
            {
                var offset = Math.Min(skip, span.Text.Length);

                skip -= offset;

                if (offset == span.Text.Length) continue;

                var foreground = Foreground(span.Foreground, update.IsError);

                rendered.Append(span.Text[offset..], Style.Parse(span.Bold ? $"bold {foreground}" : foreground));
            }

            _console.Write(rendered);
            _console.Profile.Out.Writer.Flush();
            _stream = update.IsError;
            _rendered = plain;
            _renderWidth = _console.Profile.Width;
            _lastOutput = _clock.GetTimestamp();

            if (update.CompleteLine)
            {
                FinishLine();
                if (_draft.Text.Length > 0) ShowTransient(DraftLabel());
            }
        }
    }

    /// <summary>Stops running or stopping notices after process completion.</summary>
    public void Complete(CommandExecutionResult result)
    {
        try
        {
            lock (_gate)
            {
                _state = result.State;
                _inline?.EndReply(InputWasSent);
            }
        }
        finally
        {
            _shutdown.Cancel();
        }
    }

    /// <summary>Stops polling before the next prompt can acquire terminal input.</summary>
    public void Dispose()
    {
        _shutdown.Cancel();

        try { _monitor.GetAwaiter().GetResult(); }
        finally
        {
            lock (_gate)
            {
                if (_inline is null)
                {
                    ClearTransient();
                    if (_stream.HasValue) FinishLine();
                }
                _input?.TryComplete();
                _disposed = true;
            }
            _paste?.Dispose();
            _shutdown.Dispose();
            _stop.Dispose();
        }
    }

    #endregion

    #region Implementation

    /// <summary>Updates the clock even while the input reader waits for a complete key or paste.</summary>
    private async Task MonitorSilenceAsync()
    {
        using var timer = new PeriodicTimer(_inline is null ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false))
                ReportSilence();
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Polls for replies and Escape until the command releases the keyboard.</summary>
    private async Task MonitorInputAsync()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                if (_console.Profile.Capabilities.Interactive && !_stop.IsCancellationRequested)
                {
                    while (!_shutdown.IsCancellationRequested && (_reader?.HasPendingKey == true || _console.Input.IsKeyAvailable()))
                    {
                        var entry = await ReadEventAsync().ConfigureAwait(false);
                        if (_shutdown.IsCancellationRequested) break;
                        if (entry.Key is { Key: ConsoleKey.Escape })
                        {
                            lock (_gate)
                            {
                                if (_state != CommandRunState.Running) break;
                                _state = CommandRunState.StopRequested;
                                if (_inline is null)
                                {
                                    ClearTransient();
                                    if (_stream.HasValue) FinishLine();
                                    _console.WriteLine(_text.Text("Command.Stopping"));
                                }
                                else PaintInline(_clock.GetTimestamp());
                            }
                            await _stop.CancelAsync().ConfigureAwait(false);
                            break;
                        }
                        lock (_gate)
                        {
                            if (_state != CommandRunState.Running) break;
                            if (_inline is not null && entry.Key is { } key && _inline.Handle(key, _input is not null && !_inputClosed))
                            {
                                _inlineInputNotice = null;
                                PaintInline(_clock.GetTimestamp());
                                continue;
                            }
                            if (_input is not null && !_inputClosed)
                            {
                                _inline?.BeginReply();
                                EditReply(entry);
                            }
                        }
                    }
                }

                await Task.Delay(50, _shutdown.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reads one reply edit or stop request using the lifetime of this command.</summary>
    private async Task<TerminalInputEvent> ReadEventAsync()
    {
        if (_reader is not null)
        {
            try { return await _reader.ReadAsync(_shutdown.Token).ConfigureAwait(false); }
            catch (InteractiveFlowCanceledException)
            {
                return new(Key: new ConsoleKeyInfo('\u001b', ConsoleKey.Escape, false, false, false));
            }
        }
        var key = await (_console.Input is EscapeAwareConsoleInput wrapped
            ? wrapped.ReadRawKeyAsync(true, _shutdown.Token)
            : _console.Input.ReadKeyAsync(true, _shutdown.Token)).ConfigureAwait(false);
        return new(Key: key);
    }

    /// <summary>Buffers typed or pasted replies until Enter sends a line or Ctrl+D sends EOF.</summary>
    private void EditReply(TerminalInputEvent entry)
    {
        if (_inputClosed || _input is null) return;
        if (entry.Key is { } key && (key is { Key: ConsoleKey.Enter, Modifiers: 0 }
            || key is { Key: ConsoleKey.D, Modifiers: ConsoleModifiers.Control }))
        {
            var eof = key.Key == ConsoleKey.D;
            var reply = _draft.Text;
            if (!eof && !reply.EndsWith('\n')) reply += "\n";
            if (reply.Length > 0 && !_input.TryWrite(reply))
            {
                WriteInputNotice(_text.Text("Command.StdinUnsent"));
                return;
            }
            InputWasSent |= reply.Length > 0;
            _draft = new(ReplyLimit);
            if (eof)
            {
                _input.TryComplete();
                _inputClosed = true;
            }
            _inline?.EndReply(InputWasSent);
            ShowReply(_inline is null ? eof ? "stdin · EOF" : "stdin ↵" : null);
            return;
        }

        if (entry.PasteTooLong || (entry.Paste is { } paste && !_draft.Insert(paste))
            || (entry.Key is { } edit && !_draft.Edit(edit)))
        {
            WriteInputNotice(_text.Text("Chat.InputTooLong", ReplyLimit));
            return;
        }
        ShowReply();
    }

    /// <summary>Updates the reply editor or its transient confirmation without disturbing live output.</summary>
    private void ShowReply(string? notice = null)
    {
        if (_inline is null) ShowTransient(notice ?? DraftLabel());
        else
        {
            _inlineInputNotice = notice;
            PaintInline(_clock.GetTimestamp());
        }
    }

    /// <summary>Shows the editable text near the caret using safe terminal characters.</summary>
    private string DraftLabel()
    {
        var width = Math.Max(1, _console.Profile.Width / 3);
        var before = TerminalText.ClipMiddle(_draft.Text[.._draft.Cursor], width);
        var after = TerminalText.Clip(_draft.Text[_draft.Cursor..], width);
        return "stdin › " + TerminalText.Safe(before).Replace('\n', '↵') + "▏" + after;
    }

    /// <summary>Leaves a rejected reply editable and shows the reason beside the output.</summary>
    private void WriteInputNotice(string message)
    {
        if (_inline is not null)
        {
            ShowReply(message);
            return;
        }
        ClearTransient();
        DetachOutput();
        _console.WriteLine(message);
    }

    /// <summary>Leaves an unfinished child prompt visible above the temporary input or status row.</summary>
    private void DetachOutput()
    {
        if (!_stream.HasValue || _detached) return;
        _console.WriteLine();
        _detached = true;
    }

    /// <summary>Replaces the command's status row without wrapping into the terminal corner.</summary>
    private void ShowTransient(string message)
    {
        ClearTransient();
        DetachOutput();
        var line = TerminalText.Clip(message, Math.Max(0, _console.Profile.Width - 1));
        _console.Write(new Text(line, Style.Parse(TerminalTheme.Info)));
        _console.Profile.Out.Writer.Flush();
        _transientCells = TerminalText.Width(line);
    }

    /// <summary>Clears only the current owned line when it still fits after a resize.</summary>
    private void ClearTransient()
    {
        if (_transientCells == 0) return;
        if (_canRedraw && _transientCells < _console.Profile.Width)
            _console.Profile.Out.Writer.Write("\r\u001b[2K");
        else
            _console.WriteLine();
        _transientCells = 0;
    }

    /// <summary>Updates elapsed and idle durations while the foreground command is quiet.</summary>
    internal void ReportSilence()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = _clock.GetTimestamp();
            if (_inline is not null)
            {
                if (_state is CommandRunState.Running or CommandRunState.StopRequested
                    && (_inlineDirty || _inlineFrame != InlineFrame(_clock.GetElapsedTime(_started, now))))
                {
                    PaintInline(now);
                }
                return;
            }
            if (_state != CommandRunState.Running) return;
            var idle = _clock.GetElapsedTime(_lastOutput ?? _started, now);
            if (idle < _silenceNoticeInterval || _clock.GetElapsedTime(_lastNotice, now) < _silenceNoticeInterval) return;
            var elapsed = TimeSpan.FromSeconds((long)_clock.GetElapsedTime(_started, now).TotalSeconds).ToString("c");
            var idleText = TimeSpan.FromSeconds((long)idle.TotalSeconds).ToString("c");
            var label = _lastOutput.HasValue ? _text.Text("Command.Quiet", elapsed, idleText)
                : _text.Text("Command.NoOutputYet", elapsed);
            if (_console.Profile.Capabilities.Interactive) label += " · " + _text.Text("Command.StopKey");
            if (_canRedraw)
            {
                if (_draft.Text.Length > 0) label = DraftLabel() + "  ·  " + elapsed;
                ShowTransient(label);
            }
            else
            {
                if (_stream.HasValue) FinishLine();
                _console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(label)}[/]");
            }
            _lastNotice = now;
        }
    }

    /// <summary>Draws one synchronized execution frame and coalesces stream updates between frames.</summary>
    private void PaintInline(long now)
    {
        var elapsed = _clock.GetElapsedTime(_started, now);
        var idle = _clock.GetElapsedTime(_lastOutput ?? _started, now);
        _inline!.Paint(elapsed, idle, _state, _input is null ? null : _draft,
            _inputClosed, _inlineInputNotice);
        _inlineFrame = InlineFrame(elapsed);
        _inlineDirty = false;
    }

    /// <summary>Tracks the displayed timer and viewport so silent processes repaint on resize.</summary>
    private (int Width, int Height, long Tick) InlineFrame(TimeSpan elapsed) =>
        (_console.Profile.Width, _console.Profile.Height, TerminalSession.For(_console).Options.NoAnimation
            ? (long)elapsed.TotalSeconds : (long)elapsed.TotalMilliseconds / 180);

    /// <summary>Restricts erasure to unwrapped ASCII rows with unchanged terminal dimensions.</summary>
    private bool CanRewrite() => _console.Profile.Capabilities.Ansi
        && _renderWidth == _console.Profile.Width
        && _rendered.Length < Math.Max(1, _renderWidth - 1)
        && _rendered.All(character => character is >= ' ' and <= '~');

    /// <summary>Closes the current child-owned line without clearing terminal history.</summary>
    private void FinishLine()
    {
        if (!_detached) _console.WriteLine();
        _detached = false;
        _stream = null;
        _rendered = "";
    }

    /// <summary>Maps supported SGR foreground colors to trusted Spectre styles.</summary>
    /// <param name="code">A normalized basic ANSI foreground code.</param>
    /// <param name="isError">Whether the text originated on stderr.</param>
    internal static string Foreground(int code, bool isError) => code switch
    {
        30 or 90 => TerminalTheme.Muted,
        31 => "red",
        32 => "green",
        33 => "yellow",
        34 => "blue",
        35 => "purple",
        36 => "teal",
        37 => "silver",
        91 => "red1",
        92 => "green1",
        93 => "yellow1",
        94 => "dodgerblue1",
        95 => "magenta1",
        96 => "cyan1",
        97 => "white",
        _ => isError ? TerminalTheme.Warning : TerminalTheme.Primary
    };

    #endregion
}
