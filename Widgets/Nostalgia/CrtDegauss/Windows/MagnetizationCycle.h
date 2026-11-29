// SPDX-License-Identifier: MIT
#pragma once

#include <algorithm>

namespace degauss
{
    inline constexpr double PulseSeconds = 1.8;
    inline constexpr int DefaultMinutes = 15;
    inline constexpr int MaximumMinutes = 120;

    struct Frame
    {
        double amount{};
        double pulse = -1;
        double remaining{};
        bool due{};
        bool notify{};
    };

    class Cycle
    {
    public:
        void Start(double now, int minutes)
        {
            started = now;
            duration = minutes * 60.0;
            degaussing = false;
            holding = false;
        }

        void SetMinutes(double now, int minutes)
        {
            const double progress = Progress(now);
            duration = minutes * 60.0;
            started = now - progress * duration;
        }

        bool Degauss(double now, double visibleStrength = 0)
        {
            if (degaussing) return false;
            beforeDegauss = std::max(Smooth(Progress(now)), std::clamp(visibleStrength, 0.0, 1.0));
            degaussStarted = now;
            degaussing = true;
            return true;
        }

        bool ShowNow()
        {
            if (degaussing) return false;
            holding = true;
            return true;
        }

        Frame Sample(double now)
        {
            if (degaussing)
            {
                const double progress = std::max(0.0, (now - degaussStarted) / PulseSeconds);
                if (progress < 1)
                    return {beforeDegauss * (1 - Smooth(progress)), progress};
                started = now;
                degaussing = holding = false;
            }
            if (holding) return {1, -1, 0, true, false};
            const double remaining = (started + duration) - now;
            if (remaining <= 0) {
                holding = true;
                return {1, -1, 0, true, true};
            }
            return {Smooth(Progress(now)), -1, remaining};
        }

        bool Degaussing() const { return degaussing; }

    private:
        static double Smooth(double t) { return t * t * (3 - 2 * t); }

        double Progress(double now) const
        {
            return holding ? 1.0 : std::clamp((now - started) / duration, 0.0, 1.0);
        }

        double duration = DefaultMinutes * 60.0;
        double started{}, degaussStarted{}, beforeDegauss{};
        bool degaussing{}, holding{};
    };
}
