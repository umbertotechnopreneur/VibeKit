// SPDX-License-Identifier: MIT
#include "../Windows/MagnetizationCycle.h"
#include <cmath>
#include <cstdlib>
#include <iostream>

int main()
{
    const auto check = [](bool condition, const char* message) {
        if (!condition) {
            std::cerr << message << '\n';
            std::exit(EXIT_FAILURE);
        }
    };
    degauss::Cycle cycle;
    cycle.Start(100, 15);
    check(cycle.Sample(100).amount == 0, "Start clean");
    double previousAmount = 0;
    for (int second = 101; second < 1000; ++second) {
        const auto frame = cycle.Sample(second);
        check(frame.amount > previousAmount && frame.amount < 1 && !frame.due && !frame.notify && frame.pulse < 0,
            "Buildup grows continuously without a pulse or an early reminder");
        previousAmount = frame.amount;
    }
    const auto due = cycle.Sample(1000);
    check(due.amount == 1 && due.due && due.notify, "Notify at the configured interval");
    cycle.SetMinutes(1100, 20);
    const auto held = cycle.Sample(1200);
    check(held.amount == 1 && held.due && held.remaining == 0 && held.pulse < 0 && !held.notify,
        "Full strength holds through interval changes without repeating the reminder");
    check(cycle.Degauss(1500) && !cycle.Degauss(1500.2), "One degauss pulse at a time");
    const auto pulse = cycle.Sample(1500 + degauss::PulseSeconds / 2);
    check(std::abs(pulse.amount - 0.5) < 1e-9 && std::abs(pulse.pulse - 0.5) < 1e-9, "Pulse removes patches");
    const auto clean = cycle.Sample(1502);
    check(clean.amount == 0 && clean.pulse == -1 && clean.remaining == 1200 && !clean.notify, "Clean display starts a new cycle");
    check(cycle.Sample(2702).notify, "The new cycle can notify again");
    cycle.Start(3000, 15);
    check(cycle.ShowNow(), "Show now is accepted when idle");
    const auto shown = cycle.Sample(3001);
    check(shown.amount == 1 && shown.due && !shown.notify, "Show now reaches full strength without a redundant notification");
    check(cycle.Degauss(3002) && !cycle.ShowNow(), "Show now does not interrupt degaussing");
    check(cycle.Sample(3004).amount == 0, "The normal cycle restarts after manual degaussing");
    cycle.Start(5000, 15);
    check(cycle.Degauss(5001, 0.8), "Pulse may start while patches are being previewed");
    check(cycle.Sample(5001).amount == 0.8, "Pulse starts from the visible patch strength");
    check(std::abs(cycle.Sample(5001 + degauss::PulseSeconds / 2).amount - 0.4) < 1e-9,
        "Visible patches fade continuously during the pulse");
    cycle.Start(6000, 15);
    check(cycle.Sample(6450).amount == 0.5, "Half strength halfway through the interval");
    cycle.SetMinutes(6450, 20);
    check(cycle.Sample(6450).amount == 0.5 && cycle.Sample(6450).remaining == 600,
        "Changing the interval preserves visible strength and rescales the remaining time");
    check(!cycle.Sample(7049).notify && cycle.Sample(7050).notify && !cycle.Sample(9000).notify,
        "The revised deadline produces a single reminder");
    cycle.Start(10000, 1);
    const auto late = cycle.Sample(10065);
    check(late.amount == 1 && late.due && late.notify && !cycle.Sample(10100).notify,
        "A late timer tick catches the deadline without replaying earlier frames");
    std::cout << "PASS Windows magnetization cycle and one reminder per cycle\n";
}
