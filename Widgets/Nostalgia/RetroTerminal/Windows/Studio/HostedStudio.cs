// SPDX-License-Identifier: MIT
using Tools.Widgets;

namespace RetroStudio;

public static class HostedStudio
{
    public static HostedEffect Create()
    {
        var studio = new MainWindow();
        return new HostedEffect(studio, () => studio.IsEffectActive, studio.SetEffectFromLauncher,
            studio.RestoreWindow, studio.QuitAsync, studio.SetSuspended).TrackWindow();
    }
}
