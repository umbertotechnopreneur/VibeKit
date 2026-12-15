// SPDX-License-Identifier: MIT
using Microsoft.UI.Xaml;

namespace Tools.Widgets;

/// <summary>An effect panel and its engine, owned by the Nostalgia dispatcher.</summary>
public sealed class HostedEffect(Window window, Func<bool> active, Action<bool> setActive,
    Action reveal, Func<Task> close, Action<bool> setSuspended)
{
    public bool IsClosed { get; private set; }
    public bool IsActive => !IsClosed && active();

    public void SetActive(bool enabled) => setActive(enabled);
    public void SetSuspended(bool suspended)
    {
        if (!IsClosed) setSuspended(suspended);
    }
    public void Reveal() => reveal();
    public Task CloseAsync() => close();

    public HostedEffect TrackWindow()
    {
        window.Closed += (_, _) => IsClosed = true;
        return this;
    }
}
