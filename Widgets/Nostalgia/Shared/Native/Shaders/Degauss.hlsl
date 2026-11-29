// SPDX-License-Identifier: MIT
Texture2D Desktop : register(t0);
SamplerState LinearClamp : register(s0);

cbuffer Parameters : register(b0)
{
    float4 Surface;
    float4 Phosphor;
    float4 Scan;
    float4 Tone;
    float4 Finish;
    float4 Glitch;
    float4 Target; // w is set by an upstream presenter that needs an opaque output
    float4 Effect; // strength, patch preset (1–6), pulse progress (-1 when idle), cycle seed
    float4 Vignette; // intensity, radius, softness, aspect
    float4 VignetteColor; // straight RGB, enabled
};

// Integer hashing keeps the geometry identical across frames and shader compilations.
float patchRandom(uint n) {
    n ^= n >> 16;
    n *= 0x7feb352du;
    n ^= n >> 15;
    n *= 0x846ca68bu;
    n ^= n >> 16;
    return float(n & 0x00ffffffu) / 16777216.0;
}
float patchWeight(float2 uv, float seed, float side, float radiusScale, float amount) {
    uint key = (uint)seed;
    float along = lerp(0.3, 0.7, patchRandom(key + 1u));
    float2 center = side < 1.0 ? float2(along, 0.25) : side < 2.0 ? float2(0.75, along) :
        side < 3.0 ? float2(along, 0.75) : float2(0.25, along);
    float2 radius = float2(0.18 + 0.22 * patchRandom(key + 2u),
                           0.18 + 0.25 * patchRandom(key + 3u));
    float2 offset = (uv - center) / radius;
    float distanceSquared = dot(offset, offset);
    float2 direction = offset * rsqrt(max(distanceSquared, 0.000001));
    float2 shape = float2(patchRandom(key + 5u), patchRandom(key + 6u)) - 0.5;
    // Opposite directions share the same outline, keeping the visible center stable as it grows.
    float outline = 1.0 + 0.4 * shape.x * (direction.x * direction.x - direction.y * direction.y) +
        0.5 * shape.y * direction.x * direction.y;
    float size = radiusScale * lerp(0.12, 1.0, amount) * outline;
    return amount * exp2(-4.0 * distanceSquared / (size * size));
}

float degaussAngle(float phase)
{
    phase = saturate(phase);
    float envelope = smoothstep(0.0, 0.04, phase) * (1.0 - smoothstep(0.2, 1.0, phase));
    return 0.5235988 * envelope * sin(phase * 25.1327412);
}

float2 rotateAroundCenter(float2 uv, float angle, float aspect)
{
    float2 position = (uv - 0.5) * float2(aspect, 1.0);
    float sine, cosine;
    sincos(angle, sine, cosine);
    return float2(cosine * position.x - sine * position.y,
        sine * position.x + cosine * position.y) / float2(aspect, 1.0) + 0.5;
}

float3 sampleComposedFrame(float2 uv)
{
    float3 pixel = Desktop.Sample(LinearClamp, uv).rgb;
    [branch] if (VignetteColor.a > 0.0) {
        // Match Vignette's 512px gradient and premultiplied 8-bit alpha.
        float2 gridPosition = floor(saturate(uv) * 511.0) / 511.0 * 2.0 - 1.0;
        float2 ellipse = gridPosition * float2(1.0 / Vignette.w, Vignette.w);
        float radius = sqrt(dot(ellipse, ellipse) * 0.5);
        float alpha = round(Vignette.x * smoothstep(Vignette.y, Vignette.y + Vignette.z, radius) * 255.0) / 255.0;
        pixel = pixel * (1.0 - alpha) + round(VignetteColor.rgb * alpha * 255.0) / 255.0;
    }
    return pixel;
}

struct Vertex
{
    float4 Position : SV_POSITION;
    float2 UV : TEXCOORD0;
};

Vertex VSMain(uint id : SV_VertexID)
{
    Vertex vertex;
    vertex.UV = float2((id << 1) & 2, id & 2);
    vertex.Position = float4(vertex.UV * float2(2, -2) + float2(-1, 1), 0, 1);
    return vertex;
}

float4 PSMain(Vertex vertex) : SV_TARGET
{
    float2 local = vertex.UV;
    float phase = Effect.z;
    float preset = Effect.y;
    float seed = Effect.w;
    float radius = (preset == 2.0 || preset == 6.0) ? 1.25 : (preset == 3.0 ? 0.78 : 1.0);
    float peakOpacity = preset == 4.0 ? 0.22 : (preset >= 5.0 ? 0.50 : 0.35);
    float amount = saturate(Effect.x);
    float greenSide = floor(patchRandom((uint)seed) * 4.0);
    float redSide = fmod(greenSide + 2.0, 4.0);
    float greenWeight = peakOpacity * patchWeight(local, seed, greenSide, radius, amount);
    float redWeight = peakOpacity * patchWeight(local, seed + 19.0, redSide, radius, amount);
    float saturation = lerp(0.35, 1.0, amount);
    float3 green = lerp(0.57, float3(0.22, 0.90, 0.32), saturation);
    float3 red = lerp(0.57, float3(0.96, 0.20, 0.15), saturation);
    float opacity = greenWeight + redWeight;
    float3 patches = green * greenWeight + red * redWeight;
    [branch] if (phase < 0.0) return float4(patches, opacity);

    float aspect = Surface.x / Surface.y;
    float2 current = rotateAroundCenter(local, degaussAngle(phase), aspect);
    // Sample earlier rotation positions during the pulse to create a short motion trail.
    float3 pixel = sampleComposedFrame(current) * 0.40;
    pixel += sampleComposedFrame(rotateAroundCenter(local, degaussAngle(phase - 0.012), aspect)) * 0.25;
    pixel += sampleComposedFrame(rotateAroundCenter(local, degaussAngle(phase - 0.024), aspect)) * 0.18;
    pixel += sampleComposedFrame(rotateAroundCenter(local, degaussAngle(phase - 0.036), aspect)) * 0.11;
    pixel += sampleComposedFrame(rotateAroundCenter(local, degaussAngle(phase - 0.048), aspect)) * 0.06;
    // Crossfade the captured desktop rather than toggling the whole overlay.
    float pulseCoverage = smoothstep(0.0, 0.12, phase) * (1.0 - smoothstep(0.80, 1.0, phase));
    if (Target.w > 0.5) {
        float3 composed = lerp(sampleComposedFrame(local), pixel, pulseCoverage);
        return float4(patches + composed * (1.0 - opacity), 1.0);
    }
    float backgroundAlpha = (1.0 - opacity) * pulseCoverage;
    return float4(patches + pixel * backgroundAlpha, opacity + backgroundAlpha);
}
