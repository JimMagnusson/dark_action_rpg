// Volumetric fog for the Abyss (AbyssVolumetricFog.cs). Full-screen pass after opaques at the low internal
// resolution: marches each pixel's view ray through a density field lit by a baked light grid, then picks,
// with a dither, either the scene pixel or a haze colour from the palette. Output is always a palette colour.
Shader "Hidden/DitherPipeline/AbyssVolumetricFog"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off Blend Off

        Pass
        {
            Name "AbyssVolumetricFog"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE3D(_FogLight);   SAMPLER(sampler_FogLight);   // R = direct light, G = sky light
            TEXTURE3D(_FogNoise);   SAMPLER(sampler_FogNoise);   // tileable fbm, repeat
            TEXTURE2D(_FogRamp);                                 // palette (bands x rows)
            TEXTURE2D(_FogDitherTex);                            // fallback threshold pattern (blue noise)

            float4 _FogLightMin, _FogLightSize;
            float4 _FogMarch;       // x = steps, y = max distance, z = lowest fog y, w = highest fog y
            float4 _FogHaze;        // x = density at rim, y = deep density, z = deep depth, w = surface density
            float4 _FogTier;        // x = tier band density, y = half thickness, z = gap density, w = gap half thickness
            float4 _FogTierY;       // band centres (1e6 = unused)
            float _FogTierCount, _FogTierSpacing;
            float4 _FogNoiseParams; // x = 1/scale, y = strength
            float4 _FogWind;        // xyz = noise offset (m)
            float4 _FogLighting;    // x = ambient, y = sky, z = direct, w = shaft dust density
            float4 _FogLook;        // x = palette row, y = max opacity, z = dither strength
            float4 _FogRampSize;    // xy = bands, rows
            float4 _FogDitherSize;

            // Globals shared with DitherRampLit (unset = 0).
            TEXTURE2D(_DitherPatternTex);
            float4 _DitherPatternSize;
            float _DitherGrainScale;

            float Threshold(float2 pix)
            {
                float grain = max(_DitherGrainScale, 1.0);
                uint2 p = uint2(floor(pix / grain));
                if (_DitherPatternSize.x > 0.0)
                    return LOAD_TEXTURE2D(_DitherPatternTex, p % uint2(_DitherPatternSize.xy)).r;
                uint2 size = max(uint2(_FogDitherSize.xy), uint2(1, 1));
                return LOAD_TEXTURE2D(_FogDitherTex, p % size).r;
            }

            float Band(float y, float centre, float halfThickness)
            {
                float x = (y - centre) / halfThickness;
                return exp(-x * x);
            }

            // Fog density (per m) at a world position, before the wisps.
            float Layers(float3 p)
            {
                float rim = _FogMarch.w - 150.0;
                float depth = rim - p.y;
                float d = depth < 0.0
                    ? _FogHaze.w
                    : lerp(_FogHaze.x, _FogHaze.y, smoothstep(0.0, 1.0, saturate(depth / _FogHaze.z)));
                [unroll] for (int k = 0; k < 4; k++)
                {
                    if (k < (int)_FogTierCount)
                    {
                        float c = _FogTierY[k];
                        d += _FogTier.x * Band(p.y, c, _FogTier.y);
                        d += _FogTier.z * Band(p.y, c + _FogTierSpacing * 0.5, _FogTier.w);
                    }
                }
                return d;
            }

            float Wisps(float3 p)
            {
                float3 q = (p + _FogWind.xyz) * _FogNoiseParams.x;
                float n = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, q, 0).r * 0.65
                        + SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, q * 2.7 + 0.37, 0).r * 0.35;
                // Mean ~1: thick billows and clear gaps rather than a uniform veil.
                float w = smoothstep(0.32, 0.72, n) * 2.0;
                return lerp(1.0, w, _FogNoiseParams.y);
            }

            float2 AirLight(float3 p)
            {
                float3 uvw = (p - _FogLightMin.xyz) / _FogLightSize.xyz;
                if (uvw.y >= 1.0) return float2(1.0, 1.0); // above the grid: open sky
                return SAMPLE_TEXTURE3D_LOD(_FogLight, sampler_FogLight, saturate(uvw), 0).rg;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                half4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);

                float raw = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    bool sky = raw <= 1e-7;
                #else
                    bool sky = raw >= 1.0 - 1e-7;
                    raw = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, raw);
                #endif
                float3 ro = GetCameraPositionWS();
                float3 world = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
                float3 rd = world - ro;
                float dist = length(rd);
                rd /= max(dist, 1e-4);
                if (sky) dist = _FogMarch.y;
                dist = min(dist, _FogMarch.y);

                // Clip the ray to the slab of air that has fog in it.
                float yLo = _FogMarch.z, yHi = _FogMarch.w;
                float t0 = 0.0, t1 = dist;
                if (abs(rd.y) > 1e-5)
                {
                    float ta = (yLo - ro.y) / rd.y, tb = (yHi - ro.y) / rd.y;
                    t0 = max(t0, min(ta, tb));
                    t1 = min(t1, max(ta, tb));
                }
                else if (ro.y < yLo || ro.y > yHi) t1 = -1.0;
                if (t1 <= t0) return scene;

                float2 pix = input.positionCS.xy;
                float jitter = Threshold(pix + float2(23.0, 41.0));
                int steps = (int)_FogMarch.x;
                float T = 1.0, S = 0.0;
                [loop] for (int i = 0; i < steps; i++)
                {
                    // Steps grow with distance: fine detail near the camera, long strides far away.
                    float f = (i + jitter) / steps;
                    float t = t0 + (t1 - t0) * f * f;
                    float stepLen = (t1 - t0) * (2.0 * f + 1.0 / steps) / steps;
                    float3 p = ro + rd * t;
                    float2 L = AirLight(p);
                    float wisp = Wisps(p);
                    float dens = Layers(p) * wisp + _FogLighting.w * smoothstep(0.35, 0.85, L.r) * saturate(wisp) * step(p.y, yHi - 150.0);
                    float light = _FogLighting.x + L.g * _FogLighting.y + L.r * _FogLighting.z;
                    float a = 1.0 - exp(-dens * stepLen);
                    S += T * a * light;
                    T *= 1.0 - a;
                    if (T < 0.01) break;
                }

                float fog = saturate(1.0 - T) * _FogLook.y;
                float fogLight = S / max(1.0 - T, 1e-4);

                // Dithered coverage: this pixel shows fog or the scene, never a blend.
                if (Threshold(pix + float2(37.0, 11.0)) >= fog) return scene;

                float bands = max(_FogRampSize.x, 1.0), rows = max(_FogRampSize.y, 1.0);
                float n = 0.5 + (Threshold(pix) - 0.5) * _FogLook.z;
                float k = clamp(floor(saturate(fogLight) * (bands - 1.0) + n), 0.0, bands - 1.0);
                int2 texel = int2(k, rows - 1.0 - _FogLook.x);
                return half4(LOAD_TEXTURE2D(_FogRamp, texel).rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
