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

using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Coordinates conversation commands, model responses, and session status.</summary>
public sealed partial class AiConversationWorkflow
{

    #region Methods

    /// <summary>Recognizes a run directive without accepting similarly prefixed ordinary prompts.</summary>
    internal static bool TryParseRunCommand(string input, out string command)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.Equals("/run", StringComparison.OrdinalIgnoreCase))
        {
            command = string.Empty;

            return true;
        }

        if (input.StartsWith("/run ", StringComparison.OrdinalIgnoreCase))
        {
            command = input[4..].Trim();

            return true;
        }

        command = string.Empty;

        return false;
    }

    #endregion

    #region Implementation

    /// <summary>Applies a shell change to subsequent turns without overwriting the saved default.</summary>
    private bool TrySelectChatShell(string input, AppSettings settings, out AppSettings next)
    {
        next = settings;
        var parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        var directive = parts.Length > 0 && parts[0].Equals("/shell", StringComparison.OrdinalIgnoreCase);
        var name = directive && parts.Length == 2 ? parts[1] : null;

        if (!directive)
        {
            // Only a whole, unquoted user instruction switches dialect. Free-form tasks stay in the conversation.
            var request = input.TrimEnd('.', '!', ' ').ToLowerInvariant();
            string[] prefixes = ["work in ", "let's work in ", "let’s work in ", "switch to ", "lavoriamo in ", "adesso lavoriamo in ",
                "passa a ", "travaillons en ", "passons à ", "wechsle zu ", "trabajemos en ", "cambia a ", "chuyển sang "];
            var prefix = prefixes.FirstOrDefault(value => request.StartsWith(value, StringComparison.Ordinal));
            if (prefix is null) return false;
            name = request[prefix.Length..].Trim();
            if (name is not ("bash" or "powershell" or "pwsh" or "cmd" or "zsh" or "fish" or "sh" or "dash" or "nushell")) return false;
        }

        if (name is not null)
        {
            try
            {
                var preference = CommandShellResolver.Parse(name);
                var selected = CommandShellResolver.ForGeneration(preference, _text.Language);
                next = settings with { CommandShell = selected, CommandShellOverride = preference };
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                _shell.RenderWarning(_text.Text("Shell.Choose"));
            }
        }

        var choices = CommandShellResolver.ChatChoices;
        _shell.RenderNotice(_text.Text("Shell.Current", _text.Text("Shell." + next.CommandShell), choices));
        return true;
    }

    /// <summary>Changes the session approval mode locally, with an optional explicit saved default.</summary>
    private async Task<bool> HandleChatModeAsync(string input, ConversationSession memory, CancellationToken ct)
    {
        var parts = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("/mode", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 1)
        {
            _shell.RenderNotice(_text.Text("Chat.ModeHelp") + " " +
                _text.Text("Chat.SessionMode", _text.Text(memory.ExecutionMode == CommandExecutionMode.Direct ? "Chat.ModeAuto" : "Chat.ModeAsk")));
            return true;
        }

        var mode = parts[1].ToLowerInvariant();
        if (mode is not ("ask" or "auto") || parts.Length > 3
            || (parts.Length == 3 && !parts[2].Equals("default", StringComparison.OrdinalIgnoreCase)))
        {
            _shell.RenderWarning(_text.Text("Chat.ModeHelp"));
            return true;
        }

        var preference = new ChatExecutionPreference(
            mode == "ask" ? CommandExecutionMode.Confirm : CommandExecutionMode.Direct, parts.Length == 3);
        var confirmations = await _turns.ApplyDisplayIntentAsync(memory,
            new ChatDisplayIntent(null, null, preference, false), ct).ConfigureAwait(false);
        _shell.RenderMuted(TerminalConversationTurnFeedback.FormatConfirmations(confirmations, _shell.Options));
        return true;
    }

    /// <summary>Keeps skill and proposal commands local to the app, outside provider context.</summary>
    /// <param name="input">Direct user input to check for a local command.</param>
    /// <param name="settings">Current application preferences.</param>
    /// <param name="ct">Cancels the selected workflow.</param>
    /// <exception cref="OperationCanceledException">Application shutdown cancelled the workflow.</exception>
    private async Task<bool> HandleSkillsAndMemoryCommandAsync(string input, AppSettings settings, CancellationToken ct)
    {
        var parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        var command = parts.FirstOrDefault()?.ToLowerInvariant() switch
        {
            "/skills" => AppCommand.Skills,
            "/learning" => AppCommand.Learning,
            "/proposals" => AppCommand.Proposals,
            "/dream" => AppCommand.Dream,
            "/heartbeat" => AppCommand.Heartbeat,
            _ => (AppCommand?)null
        };

        if (command is null)
        {
            return false;
        }

        var hasArguments = parts.Length != 1;
        var handlerAvailable = command == AppCommand.Proposals
            ? _memoryManagerWorkflow is not null
            : _skillsAndMemoryWorkflow is not null;

        if (hasArguments || !handlerAvailable)
        {
            _shell.RenderError(_text.Text("Lab.Invalid"));

            return true;
        }

        try
        {
            if (command == AppCommand.Proposals)
            {
                await _memoryManagerWorkflow!.RunAsync(ct, selectProposals: true).ConfigureAwait(false);
            }
            else
            {
                await _skillsAndMemoryWorkflow!.RunAsync(command.Value, settings, ct).ConfigureAwait(false);
            }
        }
        catch (InteractiveFlowCanceledException) when (!ct.IsCancellationRequested)
        {
            _shell.RenderNotice(_text.Text("Common.Cancelled"));
        }
        catch (InvalidOperationException exception)
        {
            _shell.RenderError(exception.Message);
        }

        return true;
    }

    /// <summary>Handles note commands locally so private administration never becomes a model prompt.</summary>
    private async Task<bool> HandleMemoryCommandAsync(string input, CancellationToken cancellationToken)
    {
        var parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            return false;
        }

        var command = parts[0].ToLowerInvariant();

        if (command is not ("/remember" or "/memories" or "/forget"))
        {
            return false;
        }

        try
        {
            switch (command)
            {
                case "/memories" when parts.Length == 1:
                    _memoryView.Render(await _persistentMemory.ListAsync(cancellationToken).ConfigureAwait(false));
                    break;
                case "/remember" when parts.Length == 2:
                    var note = parts[1].Trim();
                    var scope = note.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (string.Equals(scope.FirstOrDefault(), "global", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(scope.FirstOrDefault(), "project", StringComparison.OrdinalIgnoreCase))
                    {
                        note = scope.Length == 2 ? scope[1].Trim() : string.Empty;
                    }
                    var saved = await _persistentMemory.RememberAsync(note, true, cancellationToken).ConfigureAwait(false);
                    _shell.RenderSuccess(_text.Text("Memory.Saved", saved.Id));
                    break;
                case "/forget" when parts.Length == 2:
                    if (_skillsAndMemoryWorkflow is not null && !_skillsAndMemoryWorkflow.ConfirmMemoryForget())
                    {
                        _shell.RenderNotice(_text.Text("Common.Cancelled"));
                        break;
                    }
                    var removed = await _persistentMemory.ForgetAsync(parts[1].Trim(), cancellationToken).ConfigureAwait(false);
                    if (removed)
                    {
                        _shell.RenderSuccess(_text.Text("Memory.Forgotten"));
                    }
                    else
                    {
                        _shell.RenderWarning(_text.Text("Memory.NotFound"));
                    }
                    break;
                default:
                    _shell.RenderError(_text.Text("Memory.Syntax"));
                    break;
            }
        }
        catch (MemoryValidationException exception)
        {
            _shell.RenderError(exception.Message);
        }

        return true;
    }

    #endregion

}
