// SPDX-License-Identifier: MIT

namespace HelpMe;

/// <summary>Signals cancellation of an interaction while the application stays open.</summary>
public sealed class InteractiveFlowCanceledException : OperationCanceledException
{
    /// <summary>Creates the cancellation signal for the current interaction.</summary>
    public InteractiveFlowCanceledException() : base("The current interactive flow was cancelled.") { }
}
