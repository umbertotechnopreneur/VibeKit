// SPDX-License-Identifier: MIT
using Tools.Widgets;

#if CRTDEGAUSS_ENGINE
namespace VibeWare.CrtDegauss;
#else
namespace VibeWare.RetroSound;
#endif

public static class HostedStudio
{
    public static HostedEffect Create()
    {
        var studio = new EffectsStudio.Studio();
        return new HostedEffect(studio, EffectsStudio.Studio.IsEffectActive,
            studio.SetEffectFromLauncher, studio.Reveal, studio.QuitAsync, studio.SetSuspended).TrackWindow();
    }
}
