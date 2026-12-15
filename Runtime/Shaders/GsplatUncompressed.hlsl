// Copyright (c) 2026 Yize Wu
// SPDX-License-Identifier: MIT

#ifndef GSPLAT_UNCOMPRESSED_INCLUDED
#define GSPLAT_UNCOMPRESSED_INCLUDED

#include "Gsplat.hlsl"
StructuredBuffer<float3> _PositionBuffer;
StructuredBuffer<float3> _ScaleBuffer;
StructuredBuffer<float4> _RotationBuffer;
StructuredBuffer<float4> _ColorBuffer;

// Per-splat data shared by the vertex shader and the projection prepass. False when behind the camera.
bool InitSplatCenter(uint id, float4x4 modelView, out SplatCenter center, out SplatCovariance cov, out float4 color)
{
    cov = (SplatCovariance)0;
    color = 0;
    float3 modelCenter = _PositionBuffer[id];
    if (!InitCenter(modelView, modelCenter, center))
        return false;
    cov = CalcCovariance(_RotationBuffer[id], _ScaleBuffer[id]);
    color = _ColorBuffer[id];
    color.rgb = color.rgb * SH_C0 + 0.5;
    return true;
}

bool InitSplatData(SplatSource source, float4x4 modelView, out SplatCenter center, out SplatCorner corner,
                   out float4 color)
{
    corner = (SplatCorner)0;
    SplatCovariance cov;
    return InitSplatCenter(source.id, modelView, center, cov, color) && InitCorner(source, cov, center, corner);
}

#ifndef SH_BANDS_0
StructuredBuffer<float3> _SHBuffer;
// SH coefficients stored per splat. Can exceed SH_COEFFS when a lower SH degree variant draws
// a higher band asset.
int _SHCoeffStride;

void InitSH(uint id, out float3 sh[SH_COEFFS])
{
    for (int i = 0; i < SH_COEFFS; i++)
        sh[i] = _SHBuffer[id * (uint)_SHCoeffStride + i];
}
#endif

#endif
