// 3D dithered mist for the Abyss (AbyssVolumetricFog.cs). The same look as the tier haze sheets (dithered alpha
// cutout of the mist pattern, shaded like the Abyss_Mist_Dither material), but as a volume instead of a plane.
// Full-screen pass after opaques at the low internal resolution: each pixel marches its view ray through a
// mist field (the sheet's noise made 3D, inside drifting banks that fill the whole pit). The first point
// where the field beats this pixel's dither threshold is the mist "surface": it is lit like the sheet (wrap
// diffuse + main light shadow over a high ambient), quantised with the same blue-noise dither, and drawn as a
// palette colour. No hit = the scene pixel is left as it is.
Shader "Hidden/DitherPipeline/AbyssVolumetricFog"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off Blend Off

        Pass
        {
            Name "AbyssMist3D"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE3D(_FogLight);   SAMPLER(sampler_FogLight);   // R = direct light, G = sky light (air light grid)
            TEXTURE3D(_FogNoise);   SAMPLER(sampler_FogNoise);   // tileable value-noise fbm (the mist texture's, in 3D), repeat
            TEXTURE2D(_FogRamp);                                 // palette (bands x rows)
            TEXTURE2D(_FogDitherTex);                            // threshold pattern (blue noise) when no global pattern is set

            float4 _FogLightMin, _FogLightSize;
            float4 _FogMarch;       // x = steps, y = max distance, z = clear radius, w = radius where the mist is full
            float4 _FogSlab;        // x = lowest mist y, y = highest mist y, z = fade height at the top and bottom (m)
            float4 _FogBandY0;      // tier floor heights (y), up to 4, for the low-lying boost
            float _FogBandCount;
            float4 _FogBand;        // x = boost band half thickness, y = 1 / pattern scale, z = vertical squash, w = boost strength
            float4 _FogShape;       // x = cutoff, y = dither amount on the cutoff, z = 1 / bank scale, w = unused
            float4 _FogBank;        // x = bank vertical squash, y = bank edge width, z = thin mist level outside the banks, w = bank threshold (from the coverage)
            float4 _FogWind;        // xyz = noise offset (m)
            float4 _FogShade;       // x = ambient, y = wrap, z = brightness, w = ambient in fully enclosed air
            float4 _FogLook;        // x = palette row, y = dither strength on the shading, z = pixel grain
            float4 _FogRampSize;    // xy = bands, rows
            float4 _FogDitherSize;

            // Globals shared with DitherRampLit (unset = 0).
            TEXTURE2D(_DitherPatternTex);
            float4 _DitherPatternSize;
            float _DitherGrainScale;

            float DitherNoise(float2 pix)
            {
                float grain = _FogLook.z * ((_DitherGrainScale > 0.0) ? _DitherGrainScale : 1.0);
                uint2 p = uint2(floor(pix / max(grain, 1.0)));
                if (_DitherPatternSize.x > 0.0)
                    return LOAD_TEXTURE2D(_DitherPatternTex, p % uint2(_DitherPatternSize.xy)).r;
                uint2 size = max(uint2(_FogDitherSize.xy), uint2(1, 1));
                return LOAD_TEXTURE2D(_FogDitherTex, p % size).r;
            }

            // The puff noise: the noise texture sampled in two rotated frames at unrelated scales, so neither its
            // 300 m tiling nor its axis-aligned lattice shows (puffs would otherwise line up in rows along x and z).
            // Must match AbyssVolumetricFog.BankNoise on the CPU, which sets the threshold for the coverage.
            static const float3x3 BankRotA = float3x3(0.788, 0.0, -0.616, 0.184, 0.954, 0.235, 0.588, -0.299, 0.752);
            static const float3x3 BankRotB = float3x3(0.276, 0.743, 0.610, -0.906, 0.044, 0.421, 0.286, -0.668, 0.688);
            float BankNoise(float3 u)
            {
                float a = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, mul(BankRotA, u) + 0.61, 0).r;
                float b = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, mul(BankRotB, u) * 0.43 + 0.17, 0).r;
                return a * 0.6 + b * 0.4;
            }

            // Mist amount 0..1 at p: the mist texture's alpha (smoothstep of an fbm) in 3D, inside drifting banks
            // that fill the whole pit (some places thick, others clear), a bit thicker low over each tier floor.
            float Mist(float3 p)
            {
                float vert = saturate((p.y - _FogSlab.x) / _FogSlab.z) * saturate((_FogSlab.y - p.y) / _FogSlab.z);
                if (vert <= 0.0) return 0.0;
                // Puffs: slow, rounded blobs of thick mist.
                float3 b = p + _FogWind.xyz * 0.4;
                float bn = BankNoise(float3(b.x, b.y * _FogBank.x, b.z) * _FogShape.z);
                float bank = smoothstep(_FogBank.w, _FogBank.w + _FogBank.y, bn);
                float boost = 0.0;
                [unroll] for (int k = 0; k < 4; k++)
                    if (k < (int)_FogBandCount)
                    {
                        float x = (p.y - _FogBandY0[k]) / _FogBand.x;
                        boost = max(boost, saturate(1.0 - x * x));
                    }
                float env = max(saturate(bank * (1.0 + _FogBand.w * boost)), _FogBank.z) * vert; // puffs, and a faint veil everywhere else
                if (env <= 0.0) return 0.0;
                // Wisps: the mist texture's pattern.
                float3 q = p + _FogWind.xyz;
                float n = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, float3(q.x, q.y * _FogBand.z, q.z) * _FogBand.y, 0).r;
                return smoothstep(0.25, 0.85, n) * env;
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

                float2 pix = input.positionCS.xy;
                float noise = DitherNoise(pix);
                // The sheet's dithered cutoff: every pixel has its own threshold, so thin mist is a sparse dither.
                float threshold = lerp(_FogShape.x, noise, _FogShape.y);
                float jitter = DitherNoise(pix + float2(37.0, 17.0));
                int steps = (int)_FogMarch.x;

                // The slab of air the mist lives in.
                float t0 = 0.0, t1 = dist;
                if (abs(rd.y) > 1e-5)
                {
                    float ta = (_FogSlab.x - ro.y) / rd.y, tb = (_FogSlab.y - ro.y) / rd.y;
                    t0 = max(t0, min(ta, tb));
                    t1 = min(t1, max(ta, tb));
                }
                else if (ro.y < _FogSlab.x || ro.y > _FogSlab.y) t1 = -1.0;
                t0 = max(t0, _FogMarch.z);
                if (t1 <= t0) return scene;

                float bestT = 1e9;
                float prevT = t0;
                [loop] for (int i = 0; i < steps; i++)
                {
                    // Steps grow with distance: fine near the camera, longer far away.
                    float f = (i + jitter) / steps;
                    float t = t0 + (t1 - t0) * f * f;
                    float near = smoothstep(_FogMarch.z, _FogMarch.w, t);
                    if (Mist(ro + rd * t) * near > threshold)
                    {
                        // Refine between the last miss and this hit.
                        float lo = prevT, hi = t;
                        [unroll] for (int j = 0; j < 5; j++)
                        {
                            float m = 0.5 * (lo + hi);
                            if (Mist(ro + rd * m) * smoothstep(_FogMarch.z, _FogMarch.w, m) > threshold) hi = m; else lo = m;
                        }
                        bestT = hi;
                        break;
                    }
                    prevT = t;
                }
                if (bestT >= 1e8) return scene;

                // Shade the hit like the sheet material: N from the field's gradient (pointing out of the mist).
                float3 p = ro + rd * bestT;
                const float e = 2.0;
                float3 g = float3(
                    Mist(p + float3(e, 0, 0)) - Mist(p - float3(e, 0, 0)),
                    Mist(p + float3(0, e, 0)) - Mist(p - float3(0, e, 0)),
                    Mist(p + float3(0, 0, e)) - Mist(p - float3(0, 0, e)));
                float3 N = dot(g, g) > 1e-8 ? -normalize(g) : float3(0, 1, 0);
                if (dot(N, rd) > 0.0) N = normalize(N - rd * 2.0 * dot(N, rd)); // facing the camera, like a two-sided sheet

                Light light = GetMainLight(TransformWorldToShadowCoord(p), p, half4(1, 1, 1, 1));
                float energy = Luminance(light.color) * light.distanceAttenuation * light.shadowAttenuation;
                float diffuse = saturate((dot(N, light.direction) + _FogShade.y) / (1.0 + _FogShade.y)) * energy;
                float2 air = AirLight(p);
                float ambient = _FogShade.x * lerp(_FogShade.w, 1.0, saturate(air.g * 1.5));
                float v = (ambient + diffuse * (1.0 - _FogShade.x)) * _FogShade.z;

                float bands = max(_FogRampSize.x, 1.0), rows = max(_FogRampSize.y, 1.0);
                float n = 0.5 + (noise - 0.5) * _FogLook.y;
                float kq = clamp(floor(saturate(v) * (bands - 1.0) + n), 0.0, bands - 1.0);
                float row = clamp(_FogLook.x, 0.0, rows - 1.0);
                return half4(LOAD_TEXTURE2D(_FogRamp, int2(kq, rows - 1.0 - row)).rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
