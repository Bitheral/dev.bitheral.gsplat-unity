// Copyright (c) 2026 Yize Wu
// SPDX-License-Identifier: MIT

#ifndef GSPLAT_VIEW_DATA_INCLUDED
#define GSPLAT_VIEW_DATA_INCLUDED

// One entry per sorted splat, written by the projection prepass (ProjectSplats.hlsl) and read by the
// vertex shader, so the per-splat projection runs once instead of once per quad corner.
// Two uint4 (32 bytes) rather than float3 members, so the layout is the same for every shader compiler.
struct SplatViewData
{
    uint4 a; // xyz: view-space center (asuint), w: ClipFactor(alpha) (asuint). w == 0 marks a culled splat.
    uint4 b; // x: axis v1, y: axis v2 (half2, pixels), z: color.rg, w: color.ba (half2)
};

// The prepass also writes 4 uint4 of metadata: rows 0-2 of the view matrix, and (P[0][0], target width,
// target height, frame). The vertex shader only uses the view data when all of them match the camera
// drawing, so a camera the prepass did not run for (another view, an XR eye) falls back to the full path.
#define GSPLAT_VIEW_META_COUNT 4

uint PackHalf2(float2 v)
{
    return f32tof16(v.x) | (f32tof16(v.y) << 16);
}

float2 UnpackHalf2(uint u)
{
    return float2(f16tof32(u & 0xFFFFu), f16tof32(u >> 16));
}

#endif
