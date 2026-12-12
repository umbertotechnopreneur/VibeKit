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

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Records session lifecycles and audit events without retaining unredacted sensitive data.</summary>
public interface IActivityAuditService
{
    #region Methods

    /// <summary>Starts an audit session with the supplied execution context.</summary>
    Task StartSessionAsync(
        string sessionId,
        string kind,
        AppSettings settings,
        object? metadata,
        CancellationToken cancellationToken);

    /// <summary>Records the final state and completion time of an audit session.</summary>
    Task CloseSessionAsync(
        string sessionId,
        string status,
        CancellationToken cancellationToken);

    /// <summary>Appends a typed event to the current audit session.</summary>
    Task AppendSessionEventAsync(
        string sessionId,
        string eventType,
        object payload,
        CancellationToken cancellationToken);

    /// <summary>Stores the redacted operational checkpoint alongside its audit event.</summary>
    Task SaveChatCheckpointAsync(string sessionId, ChatCheckpoint checkpoint, CancellationToken cancellationToken);

    /// <summary>Stores an observed, redacted command result alongside its audit event.</summary>
    Task RecordCommandResultAsync(string sessionId, CommandExecutionResult result, CancellationToken cancellationToken);

    /// <summary>Records a redacted activity audit entry.</summary>
    Task RecordAsync(
        string activityType,
        string outcome,
        string? sessionId,
        object payload,
        CancellationToken cancellationToken);

    #endregion
}

/// <summary>Persists bounded, redacted activity records for the local audit history.</summary>
public sealed class ActivityAuditService : IActivityAuditService
{
    #region Fields

    private readonly IActivityAuditStore _database;
    private readonly ISensitiveDataRedactor _redactor;
    private readonly ILogger<ActivityAuditService> _logger;

    #endregion

    #region Initialization

    /// <summary>Creates the JSON-backed activity and session ledger.</summary>
    public ActivityAuditService(IActivityAuditStore database, ISensitiveDataRedactor redactor, ILogger<ActivityAuditService>? logger = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _logger = logger ?? NullLogger<ActivityAuditService>.Instance;
    }

    #endregion

    #region Methods

    /// <summary>Creates an idempotent AI work-session header.</summary>
    public Task StartSessionAsync(
        string sessionId,
        string kind,
        AppSettings settings,
        object? metadata,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(settings);
        return _database.EnsureAiSessionAsync(
            new AiSessionRecord(
                sessionId,
                DateTimeOffset.UtcNow,
                null,
                settings.Language,
                settings.Model,
                kind,
                "active",
                SerializeSafe(metadata ?? new { })),
            cancellationToken);
    }

    /// <summary>Closes a session without allowing a secondary database failure to replace its primary outcome.</summary>
    public async Task CloseSessionAsync(string sessionId, string status, CancellationToken cancellationToken)
    {
        try
        {
            await _database.CloseAiSessionAsync(sessionId, status, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError("Session close failed. SessionId={SessionId}, Status={Status}, ErrorType={ErrorType}", sessionId, status, exception.GetType().Name);
        }
    }

    /// <summary>Appends a prompt, response, command, pruning, or error event to the ordered session ledger.</summary>
    public Task AppendSessionEventAsync(
        string sessionId,
        string eventType,
        object payload,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentNullException.ThrowIfNull(payload);
        return _database.AppendAiSessionEventAsync(CreateSessionEvent(sessionId, eventType, payload), cancellationToken);
    }

    /// <summary>Removes sensitive text from checkpoint values before committing them to conversation history.</summary>
    public Task SaveChatCheckpointAsync(string sessionId, ChatCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        var safe = checkpoint with
        {
            Goal = checkpoint.Goal is { } goal ? _redactor.Redact(goal) : null,
            WorkingDirectory = _redactor.Redact(checkpoint.WorkingDirectory),
            Messages = checkpoint.Messages.Select(message => message with { Content = _redactor.Redact(message.Content) }).ToArray(),
            Results = checkpoint.Results.Select(RedactCommandResult).ToArray()
        };
        return _database.AppendChatCheckpointAsync(CreateSessionEvent(sessionId, "chat_suspended", safe), safe, cancellationToken);
    }

    /// <summary>Commits safe observed command output as typed history and a correlated audit event.</summary>
    public Task RecordCommandResultAsync(string sessionId, CommandExecutionResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        var safe = RedactCommandResult(result);
        var sessionEvent = CreateSessionEvent(sessionId, "command_output", new
        {
            safe.Command,
            safe.Shell,
            safe.ExitCode,
            standardOutput = safe.StandardOutput,
            standardError = safe.StandardError,
            safe.TimedOut,
            safe.Cancelled,
            safe.OutputTruncated,
            safe.ElapsedMilliseconds
        });
        return _database.AppendChatCommandResultAsync(sessionEvent, safe, cancellationToken);
    }

    /// <summary>Applies the same sensitive-data boundary to persisted command history as to audit text.</summary>
    private CommandExecutionResult RedactCommandResult(CommandExecutionResult result) => result with
    {
        Command = _redactor.Redact(result.Command),
        StandardOutput = _redactor.Redact(result.StandardOutput),
        StandardError = _redactor.Redact(result.StandardError)
    };

    /// <summary>Creates a redacted audit event with a stable identity for the transaction.</summary>
    private AiSessionEventRecord CreateSessionEvent(string sessionId, string eventType, object payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return new AiSessionEventRecord(Guid.NewGuid().ToString("N"), sessionId, DateTimeOffset.UtcNow,
            eventType, SerializeSafe(payload));
    }

    /// <summary>Appends one flexible user-activity audit event with sensitive property names redacted.</summary>
    public Task RecordAsync(
        string activityType,
        string outcome,
        string? sessionId,
        object payload,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        ArgumentNullException.ThrowIfNull(payload);
        return _database.AppendActivityAuditAsync(
            new ActivityAuditRecord(
                Guid.NewGuid().ToString("N"),
                DateTimeOffset.UtcNow,
                sessionId,
                activityType,
                outcome,
                SerializeSafe(payload)),
            cancellationToken);
    }

    #endregion

    #region Implementation

    /// <summary>Serializes arbitrary audit data and redacts values whose property names indicate credentials.</summary>
    private string SerializeSafe(object payload)
    {
        var node = JsonSerializer.SerializeToNode(payload)
            ?? throw new InvalidOperationException("Audit payload serialization returned no JSON node.");
        RedactSecrets(node);
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>Walks JSON recursively and replaces credential-like properties without altering ordinary token metrics.</summary>
    private void RedactSecrets(JsonNode node)
    {
        if (node is JsonObject jsonObject)
        {
            foreach (var property in jsonObject.ToArray())
            {
                if (CredentialFieldPolicy.IsSecret(property.Key))
                {
                    jsonObject[property.Key] = "[redacted]";
                }
                else if (property.Value is JsonValue value
                         && value.TryGetValue<string>(out var text))
                {
                    jsonObject[property.Key] = _redactor.Redact(text);
                }
                else if (property.Value is not null)
                {
                    RedactSecrets(property.Value);
                }
            }
        }
        else if (node is JsonArray jsonArray)
        {
            for (var index = 0; index < jsonArray.Count; index++)
            {
                if (jsonArray[index] is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    jsonArray[index] = _redactor.Redact(text);
                }
                else if (jsonArray[index] is { } item)
                {
                    RedactSecrets(item);
                }
            }
        }
    }

    #endregion
}
