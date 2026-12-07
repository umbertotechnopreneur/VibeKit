// SPDX-License-Identifier: MIT
namespace HelpMe.Models;

/// <summary>Captures the local context and recent observed results of one deliberately suspended conversation.</summary>
public sealed record ChatCheckpoint(
    IReadOnlyList<ChatMessage> Messages,
    string? Goal,
    CommandShell Shell,
    string WorkingDirectory,
    IReadOnlyList<CommandExecutionResult> Results);
