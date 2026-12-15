// Copyright (c) 2026 Yize Wu
// SPDX-License-Identifier: MIT

// Projection prepass kernel body. Include after the compression's splat include (GsplatSpark.hlsl or
// GsplatUncompressed.hlsl), with one SH_BANDS_n defined per kernel.

#ifndef GSPLAT_PROJECT_SPLATS_INCLUDED
#define GSPLAT_PROJECT_SPLATS_INCLUDED

#include "GsplatViewData.hlsl"

uint _SplatCount;
float4x4 _MatrixMV;
float4x4 _MatrixV;
uint _FrameStamp;
int _SHDegree;
float _Brightness;
int _GammaToLinear;
StructuredBuffer<uint> _OrderBuffer;
RWStructuredBuffer<SplatViewData> _ViewData;
RWStructuredBuffer<uint4> _ViewMeta;

// Same approximation as UnityCG's GammaToLinearSpace, which the vertex shader path uses.
float3 GsplatGammaToLinear(float3 sRGB)
{
    return sRGB * (sRGB * (sRGB * 0.305306011 + 0.682171111) + 0.012522878);
}

void ProjectSplat(uint i)
{
    if (i == 0)
    {
        _ViewMeta[0] = asuint(_MatrixV[0]);
        _ViewMeta[1] = asuint(_MatrixV[1]);
        _ViewMeta[2] = asuint(_MatrixV[2]);
        _ViewMeta[3] = uint4(asuint(UNITY_MATRIX_P[0][0]), asuint(_ScreenParams.x), asuint(_ScreenParams.y),
                             _FrameStamp);
    }

    if (i >= _SplatCount)
        return;

    SplatViewData data = (SplatViewData)0; // a.w == 0: culled

    uint id = _OrderBuffer[i];
    SplatCenter center;
    SplatCovariance cov;
    float4 color;
    float2 v1, v2;
    // Nested ifs rather than &&: FXC does not short-circuit, and most culled splats fail early.
    // Below alpha 1/255 the fragment shader discards every pixel of the splat.
    if (InitSplatCenter(id, _MatrixMV, center, cov, color) && color.a >= 1.0 / 255.0)
    {
        if (CalcAxes(cov, center, v1, v2))
        {
            #ifndef SH_BANDS_0
            float3 dir = normalize(mul(center.view, (float3x3)center.modelView));
            float3 sh[SH_COEFFS];
            InitSH(id, sh);
            color.rgb += EvalSH(sh, dir, _SHDegree);
            #endif

            if (_GammaToLinear)
                color.rgb = GsplatGammaToLinear(color.rgb);
            color.rgb *= _Brightness;

            data.a = uint4(asuint(center.view), asuint(ClipFactor(color.a)));
            data.b = uint4(PackHalf2(v1), PackHalf2(v2), PackHalf2(color.rg), PackHalf2(color.ba));
        }
    }

    _ViewData[i] = data;
}

#endif
