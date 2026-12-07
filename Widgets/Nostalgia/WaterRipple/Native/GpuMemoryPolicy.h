#pragma once
#include <cstdint>

namespace RippleGpuMemoryPolicy
{
    // DXGI reports dedicated capacity and the maximum shareable system memory separately.
    // This admission threshold is not a reservation or a guarantee of the current budget.
    constexpr uint64_t MinimumBytes = 4'000'000'000ull;

    // Compare the combined capacity without overflowing when both values are large.
    constexpr bool MeetsRequirement(uint64_t dedicated, uint64_t shared) noexcept
    {
        return dedicated >= MinimumBytes || shared >= MinimumBytes - dedicated;
    }
}
