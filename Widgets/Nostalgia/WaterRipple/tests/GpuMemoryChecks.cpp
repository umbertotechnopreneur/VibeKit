#include "../Native/GpuMemoryPolicy.h"
#include <limits>

using RippleGpuMemoryPolicy::MeetsRequirement;

static_assert(!MeetsRequirement(0, 0), "An adapter with no memory must be rejected.");
static_assert(!MeetsRequirement(128ull * 1024 * 1024, 0), "128 MiB alone is insufficient.");
static_assert(MeetsRequirement(128ull * 1024 * 1024, 16ull * 1024 * 1024 * 1024),
    "An integrated GPU must be allowed to use shared system memory.");
static_assert(!MeetsRequirement(1'000'000'000, 2'999'999'999), "Reject one byte below the combined threshold.");
static_assert(MeetsRequirement(1'000'000'000, 3'000'000'000), "Accept the exact combined threshold.");
static_assert(MeetsRequirement(0, 4'000'000'000), "Dedicated memory is not required.");
static_assert(MeetsRequirement(4'000'000'000, 0), "Dedicated GPUs retain support.");
static_assert(MeetsRequirement(std::numeric_limits<uint64_t>::max(), 1), "Large capacities must not overflow.");
