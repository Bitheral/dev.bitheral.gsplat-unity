// Copyright (c) 2026 Yize Wu
// SPDX-License-Identifier: MIT

#ifndef GSPLAT_DEPTH_KEY_INCLUDED
#define GSPLAT_DEPTH_KEY_INCLUDED

// Non-zero: emit 16-bit keys so the radix sort only needs 2 passes instead of 4.
uint _DepthKey16;
// x = view-space depth mapped to key 0, y = 1 / depth range.
float2 _DepthKeyRange;

// Returns the sort key for a view-space depth. The sort is ascending, so the farthest splat
// (most negative z) comes first.
float DepthKey(float viewZ)
{
    if (_DepthKey16 == 0)
        return viewZ;

    // Quantize to 16 bits over the renderer's depth range. OR-ing into the bits of 1.0f keeps the
    // stored value a normal float in [1, 2). Its low 16 bits are the key, so a 2-pass radix sort on
    // the low bytes and a float comparison both give the same order.
    uint key = (uint)(saturate((viewZ - _DepthKeyRange.x) * _DepthKeyRange.y) * 65535.0);
    return asfloat(0x3F800000u | key);
}

#endif
