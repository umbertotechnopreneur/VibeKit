// SPDX-License-Identifier: MIT

using System.Text.Json;
using HelpMe.Models;
using Microsoft.Data.Sqlite;

namespace HelpMe.Services;

/// <summary>Reads operational conversation history independently of audit payloads.</summary>
public interface IConversationHistoryStore
{
    /// <summary>Loads the latest explicitly saved conversation checkpoint.</summary>
    Task<ChatCheckpoint?> GetLatestChatCheckpointAsync(CancellationToken cancellationToken);

    /// <summary>Loads recent observed command results in chronological order for one session.</summary>
    Task<IReadOnlyList<CommandExecutionResult>> GetChatResultsAsync(string sessionId, int limit, CancellationToken cancellationToken);
}

public sealed partial class SqliteDatabaseService
{
    /// <summary>Loads the latest explicit suspension from the checkpoint table.</summary>
    public async Task<ChatCheckpoint?> GetLatestChatCheckpointAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT goal, shell, working_directory, messages_json, results_json
            FROM chat_checkpoints ORDER BY occurred_unix DESC, rowid DESC LIMIT 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;

        var messages = JsonSerializer.Deserialize<ChatMessage[]>(reader.GetString(3))
            ?? throw new InvalidDataException("A chat checkpoint must contain a message array.");
        var results = JsonSerializer.Deserialize<CommandExecutionResult[]>(reader.GetString(4))
            ?? throw new InvalidDataException("A chat checkpoint must contain a result array.");
        return new ChatCheckpoint(messages, reader.IsDBNull(0) ? null : reader.GetString(0),
            (CommandShell)reader.GetInt32(1), reader.GetString(2), results);
    }

    /// <summary>Reads bounded command history without decoding audit events.</summary>
    public async Task<IReadOnlyList<CommandExecutionResult>> GetChatResultsAsync(string sessionId, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT command, shell, exit_code, standard_output, standard_error, timed_out, cancelled,
                   output_truncated, elapsed_ms, output_was_streamed
            FROM chat_command_results WHERE session_id = $session
            ORDER BY occurred_unix DESC, rowid DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$session", sessionId);
        command.Parameters.AddWithValue("$limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<CommandExecutionResult>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new CommandExecutionResult(reader.GetString(0), reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.GetString(3), reader.GetString(4), reader.GetBoolean(5), reader.GetBoolean(7), reader.GetInt64(8))
            {
                Shell = (CommandShell)reader.GetInt32(1),
                Cancelled = reader.GetBoolean(6),
                OutputWasStreamed = reader.GetBoolean(9)
            });
        }

        results.Reverse();
        return results;
    }

    /// <summary>Commits a safe checkpoint with the corresponding suspension event.</summary>
    public Task AppendChatCheckpointAsync(AiSessionEventRecord sessionEvent, ChatCheckpoint checkpoint, CancellationToken cancellationToken) =>
        WriteSessionEventAsync(sessionEvent, cancellationToken, async (connection, transaction) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO chat_checkpoints (id, session_id, occurred_unix, goal, shell, working_directory, messages_json, results_json)
                VALUES ($id, $session, $occurred, $goal, $shell, $directory, $messages, $results);
                """;
            BindHistoryIdentity(command, sessionEvent);
            command.Parameters.AddWithValue("$goal", (object?)checkpoint.Goal ?? DBNull.Value);
            command.Parameters.AddWithValue("$shell", (int)checkpoint.Shell);
            command.Parameters.AddWithValue("$directory", checkpoint.WorkingDirectory);
            command.Parameters.AddWithValue("$messages", JsonSerializer.Serialize(checkpoint.Messages));
            command.Parameters.AddWithValue("$results", JsonSerializer.Serialize(checkpoint.Results));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Commits a safe execution result with its observed command event.</summary>
    public Task AppendChatCommandResultAsync(AiSessionEventRecord sessionEvent, CommandExecutionResult result, CancellationToken cancellationToken) =>
        WriteSessionEventAsync(sessionEvent, cancellationToken, async (connection, transaction) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO chat_command_results (id, session_id, occurred_unix, command, shell, exit_code, standard_output,
                    standard_error, timed_out, cancelled, output_truncated, elapsed_ms, output_was_streamed)
                VALUES ($id, $session, $occurred, $command, $shell, $exit, $output, $error, $timeout, $cancelled,
                    $truncated, $elapsed, $streamed);
                """;
            BindHistoryIdentity(command, sessionEvent);
            command.Parameters.AddWithValue("$command", result.Command);
            command.Parameters.AddWithValue("$shell", (int)result.Shell);
            command.Parameters.AddWithValue("$exit", (object?)result.ExitCode ?? DBNull.Value);
            command.Parameters.AddWithValue("$output", result.StandardOutput);
            command.Parameters.AddWithValue("$error", result.StandardError);
            command.Parameters.AddWithValue("$timeout", result.TimedOut);
            command.Parameters.AddWithValue("$cancelled", result.Cancelled);
            command.Parameters.AddWithValue("$truncated", result.OutputTruncated);
            command.Parameters.AddWithValue("$elapsed", result.ElapsedMilliseconds);
            command.Parameters.AddWithValue("$streamed", result.OutputWasStreamed);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Correlates an operational history row with its independent audit event.</summary>
    private static void BindHistoryIdentity(SqliteCommand command, AiSessionEventRecord sessionEvent)
    {
        command.Parameters.AddWithValue("$id", sessionEvent.Id);
        command.Parameters.AddWithValue("$session", sessionEvent.SessionId);
        command.Parameters.AddWithValue("$occurred", sessionEvent.OccurredAt.ToUnixTimeMilliseconds());
    }
}
