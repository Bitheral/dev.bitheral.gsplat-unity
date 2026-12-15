// Copyright (c) 2025 Yize Wu
// SPDX-License-Identifier: MIT

Shader "Gsplat/Standard"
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
            #pragma multi_compile UNCOMPRESSED SPARK

            #include "UnityCG.cginc"
            #include "Gsplat.hlsl"
            #include "GsplatViewData.hlsl"
            #ifdef UNCOMPRESSED
            #include "GsplatUncompressed.hlsl"
            #endif
            #ifdef SPARK
            #include "GsplatSpark.hlsl"
            #endif


            bool _GammaToLinear;
            int _SplatCount;
            int _SplatInstanceSize;
            int _SHDegree;
            float4x4 _MATRIX_M;
            float _Brightness;
            float _ScaleFactor;
            StructuredBuffer<uint> _OrderBuffer;

            // Projection prepass output (ProjectSplats.hlsl). Always bound; only read when _UsePrepass is set.
            int _UsePrepass;
            uint _PrepassFrame;
            StructuredBuffer<SplatViewData> _ViewData;
            StructuredBuffer<uint4> _ViewMeta;

            // True when the prepass ran this frame for the view being drawn: same view matrix, focal length
            // and target size. Other cameras and XR eyes fall back to projecting in this shader.
            bool PrepassMatches()
            {
                if (_UsePrepass == 0)
                    return false;
                uint4 meta = _ViewMeta[3];
                return all(_ViewMeta[0] == asuint(UNITY_MATRIX_V[0])) &&
                       all(_ViewMeta[1] == asuint(UNITY_MATRIX_V[1])) &&
                       all(_ViewMeta[2] == asuint(UNITY_MATRIX_V[2])) &&
                       all(meta == uint4(asuint(UNITY_MATRIX_P[0][0]), asuint(_ScreenParams.x),
                                         asuint(_ScreenParams.y), _PrepassFrame));
            }

            struct appdata
            {
                float4 vertex : POSITION;
                #if !defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED) && !defined(UNITY_STEREO_INSTANCING_ENABLED)
                uint instanceID : SV_InstanceID;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            bool InitSource(appdata v, out SplatSource source)
            {
                #if !defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED) && !defined(UNITY_STEREO_INSTANCING_ENABLED)
                source.order = v.instanceID * _SplatInstanceSize + asuint(v.vertex.z);
                #else
                source.order = unity_InstanceID * _SplatInstanceSize + asuint(v.vertex.z);
                #endif

                if (source.order >= _SplatCount)
                    return false;

                source.id = 0; // read only by the full path, see vert
                source.cornerUV = float2(v.vertex.x, v.vertex.y) * _ScaleFactor;
                return true;
            }

            // half varyings: tile-based mobile GPUs write these to memory between the vertex and
            // fragment stages, and run half math at up to twice the float rate.
            struct v2f
            {
                half2 uv : TEXCOORD0;
                float4 vertex : SV_POSITION;
                half4 color: COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = discardVec;

                SplatSource source;
                if (!InitSource(v, source))
                    return o;

                if (PrepassMatches())
                {
                    // Fast path: the prepass already projected this splat; only the corner remains.
                    SplatViewData data = _ViewData[source.order];
                    float clip = asfloat(data.a.w);
                    if (clip <= 0.0)
                        return o;

                    float4 proj = mul(UNITY_MATRIX_P, float4(asfloat(data.a.xyz), 1.0));
                    proj.z = clamp(proj.z, -abs(proj.w), abs(proj.w));
                    // Same as InitCorner followed by ClipCorner.
                    float2 uv = source.cornerUV * clip;
                    float2 offset = (uv.x * UnpackHalf2(data.b.x) + uv.y * UnpackHalf2(data.b.y)) *
                                    (proj.ww / _ScreenParams.xy);

                    o.vertex = proj + float4(offset.x, _ProjectionParams.x * offset.y, 0, 0);
                    o.color = float4(UnpackHalf2(data.b.z), UnpackHalf2(data.b.w));
                    o.uv = uv;
                    return o;
                }

                source.id = _OrderBuffer[source.order];

                SplatCenter center;
                SplatCorner corner;
                float4 color;
                if (!InitSplatData(source, mul(UNITY_MATRIX_V, _MATRIX_M), center, corner, color))
                    return o;

                #ifndef SH_BANDS_0
                // calculate the model-space view direction
                float3 dir = normalize(mul(center.view, (float3x3)center.modelView));
                float3 sh[SH_COEFFS];
                InitSH(source.id, sh);
                color.rgb += EvalSH(sh, dir, _SHDegree);
                #endif

                ClipCorner(corner, color.w);

                // The colour is the same at all four corners, so per-splat colour work belongs here,
                // not in the fragment shader.
                if (_GammaToLinear)
                    color.rgb = GammaToLinearSpace(color.rgb);
                color.rgb *= _Brightness;

                o.vertex = center.proj + float4(corner.offset.x, _ProjectionParams.x * corner.offset.y, 0, 0);
                o.color = color;
                o.uv = corner.uv;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half A = dot(i.uv, i.uv);
                if (A > 1.0) discard;

                half2 absUV = abs(i.uv);
                half maxUV = max(absUV.x, absUV.y);

                half scaleFactor = (half)_ScaleFactor;
                half falloff = -exp((maxUV - scaleFactor * 1.16) * 25 * scaleFactor);
                half alpha = (exp(-A * 4.0) + falloff) * i.color.a;

                if (alpha < 1.0 / 255.0) discard;
                return half4(i.color.rgb * alpha, alpha);
            }
            ENDHLSL


        }
    }
}