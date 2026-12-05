// Volumetric fog for the Abyss (AbyssVolumetricFog.cs). Full-screen pass after opaques at the low internal
// resolution: marches each pixel's view ray through a density field lit by a baked light grid, then moves
// each pixel's palette band towards the fog's brightness (no extra dither). Output is always a palette colour.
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
            float4 _FogHaze;        // aerial haze: x = at rim, y = deep, z = deep depth, w = surface
            float4 _FogTier;        // clump density: x = extra in tier bands, y = band half thickness, z = anywhere in the pit
            float4 _FogTierY;       // band centres (1e6 = unused)
            float _FogTierCount, _FogTierSpacing, _FogRimY;
            float4 _FogNoiseParams; // x = 1/clump scale, y = clump coverage, z = 1/region scale, w = region coverage
            float4 _FogWind;        // xyz = noise offset (m)
            float4 _FogLighting;    // x = ambient, y = sky, z = direct, w = shaft dust density
            float4 _FogLook;        // x = haze palette row, y = max strength, z = fog amount where colours switch to the haze row, w = brightness
            float4 _FogRampSize;    // xy = bands, rows
            float4 _FogDitherSize;
            float4 _FogNear;        // x = clear radius, y = radius where the fog is full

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

            // Smooth aerial haze (per m): faint on the surface, thickening with depth below the rim.
            float Aerial(float3 p)
            {
                float depth = _FogRimY - p.y;
                return depth < 0.0
                    ? _FogHaze.w
                    : lerp(_FogHaze.x, _FogHaze.y, smoothstep(0.0, 1.0, saturate(depth / _FogHaze.z)));
            }

            // Where the clumps may form (per m inside a clump): anywhere in the pit, thicker in a band on each tier.
            float ClumpBase(float3 p)
            {
                float d = (_FogRimY - p.y) > 0.0 ? _FogTier.z : 0.0;
                [unroll] for (int k = 0; k < 4; k++)
                    if (k < (int)_FogTierCount) d += _FogTier.x * Band(p.y, _FogTierY[k], _FogTier.y);
                return d;
            }

            // 0..1 clump mask: big regions that are foggy or clear, and billows inside them. Mostly 0.
            float Clumps(float3 p)
            {
                float3 q = (p + _FogWind.xyz) * _FogNoiseParams.x;
                float n = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, q, 0).r * 0.7
                        + SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, q * 2.3 + 0.37, 0).r * 0.3;
                float lo = lerp(0.66, 0.36, _FogNoiseParams.y);
                float c = smoothstep(lo, lo + 0.12, n);
                float r = SAMPLE_TEXTURE3D_LOD(_FogNoise, sampler_FogNoise, (p + _FogWind.xyz * 0.3) * _FogNoiseParams.z + 0.61, 0).r;
                float rlo = lerp(0.64, 0.34, _FogNoiseParams.w);
                return c * smoothstep(rlo, rlo + 0.14, r);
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
                float jitter = 0.5; // fixed, not per pixel: a per-pixel jitter would come back as noise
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
                    float clump = Clumps(p);
                    // Clear around the camera, fog builds with distance.
                    float near = smoothstep(_FogNear.x, _FogNear.y, t);
                    float dens = (Aerial(p) + clump * ClumpBase(p) + _FogLighting.w * smoothstep(0.35, 0.85, L.r) * (0.25 + 0.75 * clump) * step(p.y, _FogRimY)) * near;
                    float light = _FogLighting.x + L.g * _FogLighting.y + L.r * _FogLighting.z;
                    float a = 1.0 - exp(-dens * stepLen);
                    S += T * a * light;
                    T *= 1.0 - a;
                    if (T < 0.01) break;
                }

                float fog = saturate((1.0 - T - 0.02) / 0.98) * _FogLook.y;
                if (fog <= 0.001) return scene;
                float fogLight = S / max(1.0 - T, 1e-4);

                // No extra dither: find which palette entry (row, band) the scene pixel is, move its brightness
                // towards the fog's, and round to the nearest band. Far, foggy surfaces calm down into flat bands.
                float bands = max(_FogRampSize.x, 1.0), rows = max(_FogRampSize.y, 1.0);
                float best = 1e9;
                int sb = 0, sr = 0;
                [loop] for (int r = 0; r < (int)rows; r++)
                {
                    [loop] for (int b = 0; b < (int)bands; b++)
                    {
                        float3 d = LOAD_TEXTURE2D(_FogRamp, int2(b, r)).rgb - scene.rgb;
                        float e = dot(d, d);
                        if (e < best) { best = e; sb = b; sr = r; }
                    }
                }
                int hazeRow = (int)(rows - 1.0 - _FogLook.x);
                bool inPalette = best < 0.003;
                float vScene = inPalette ? sb / max(bands - 1.0, 1.0) : Luminance(scene.rgb);
                int row = (inPalette && fog < _FogLook.z) ? sr : hazeRow;
                float v = lerp(vScene, saturate(fogLight * _FogLook.w), fog);
                float k = clamp(round(v * (bands - 1.0)), 0.0, bands - 1.0);
                return half4(LOAD_TEXTURE2D(_FogRamp, int2(k, row)).rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
