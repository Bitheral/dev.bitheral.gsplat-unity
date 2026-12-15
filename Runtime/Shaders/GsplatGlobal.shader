// Copyright (c) 2026 Keir Rice
// SPDX-License-Identifier: MIT
//
// Unified draw shader for global K-way merged Gaussian splatting.
// Reads from concatenated global buffers (GlobalPackedBuffer, GlobalSH*Buffers)
// via indices from GlobalOrderBuffer. Per-renderer transforms applied via
// RendererTransforms structured buffer.

Shader "Gsplat/Global"
{
    Properties {}
    SubShader
    {
        Tags
        {
            "RenderType"="Transparent"
            "Queue"="Transparent"
        }

        Pass
        {
            ZWrite Off
            Blend One OneMinusSrcAlpha
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma require compute
            #pragma multi_compile SH_BANDS_0 SH_BANDS_1 SH_BANDS_2 SH_BANDS_3 SH_BANDS_4

            #include "UnityCG.cginc"

            int _SplatInstanceSize;

            #include "GsplatSparkGlobal.hlsl"

            struct appdata
            {
                float4 vertex : POSITION;
                #if !defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED) && !defined(UNITY_STEREO_INSTANCING_ENABLED)
                uint instanceID : SV_InstanceID;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // half varyings: see Gsplat.shader. The fragment shader gets scaleFactor directly instead of
            // looking up _RendererParams for every pixel.
            struct v2f
            {
                half2 uv : TEXCOORD0;
                nointerpolation half scaleFactor : TEXCOORD1;
                float4 vertex : SV_POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = discardVec;

                #if !defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED) && !defined(UNITY_STEREO_INSTANCING_ENABLED)
                uint instanceId = v.instanceID;
                #else
                uint instanceId = unity_InstanceID;
                #endif

                GlobalSplatSource source;
                if (!InitGlobalSource(instanceId, v.vertex.xyz, source))
                    return o;

                SplatCenter center;
                SplatCorner corner;
                float4 color;
                if (!InitGlobalSplatData(source, center, corner, color))
                    return o;

                RendererParams p = _RendererParams[source.rendererId];

                #ifndef SH_BANDS_0
                // center.modelView is already computed by InitGlobalSplatData → InitCenter.
                float3 dir = normalize(mul(center.view, (float3x3)center.modelView));
                float3 sh[SH_COEFFS];
                InitGlobalSH(source, sh);
                color.rgb += EvalSH(sh, dir, (int)p.shDegree);
                #endif

                ClipCorner(corner, color.a);

                // Per-splat colour work happens once here instead of once per pixel.
                if (p.gammaToLinear)
                    color.rgb = GammaToLinearSpace(color.rgb);
                color.rgb *= p.brightness;

                o.vertex = center.proj + float4(corner.offset.x, _ProjectionParams.x * corner.offset.y, 0, 0);
                o.color  = color;
                o.uv     = corner.uv;
                o.scaleFactor = p.scaleFactor;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half A = dot(i.uv, i.uv);
                if (A > 1.0) discard;

                half2 absUV = abs(i.uv);
                half maxUV = max(absUV.x, absUV.y);

                half falloff = -exp((maxUV - i.scaleFactor * 1.16) * 25 * i.scaleFactor);
                half alpha = (exp(-A * 4.0) + falloff) * i.color.a;

                if (alpha < 1.0 / 255.0) discard;
                return half4(i.color.rgb * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
