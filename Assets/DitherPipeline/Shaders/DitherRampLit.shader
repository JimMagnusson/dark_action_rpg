// Dithered ramp shader (URP).
// Pipeline per pixel: material ID -> light value -> cavity + grunge -> quantize with
// screen-space blue noise -> colour from the ramp atlas (row = material, column = band).
//
// Material ID sources:
//   Material    : one ramp row per material (use for models with separate material slots, props, environment)
//   VertexColor : row = round(vertexColor.r * rows)   (the full Blender pipeline)
//   Texture     : row picked by matching the albedo (+ metallic) against up to 6 key colours,
//                 so a downloaded model with one texture atlas works without Blender changes.
Shader "DitherPipeline/RampLit"
{
    Properties
    {
        [Header(Ramp)]
        [NoScaleOffset] _RampTex ("Ramp Atlas (columns = bands, rows = materials)", 2D) = "white" {}
        [Enum(Material,0,VertexColor,1,Texture,2)] _IdSource ("Material ID Source", Float) = 0
        _RampRow ("Ramp Row (Material mode)", Float) = 0

        [Header(Texture ID mode)]
        _BaseMap ("Base Color / Albedo", 2D) = "white" {}
        [NoScaleOffset] _MetallicMap ("Metallic Map", 2D) = "black" {}
        _MetalWeight ("Metallic Weight In Match", Range(0, 10)) = 4
        [IntRange] _KeyCount ("Key Count", Range(1, 6)) = 4
        _Key0 ("Key 0 (rgb albedo, a metallic)", Color) = (0.55, 0.55, 0.55, 1)
        _KeyRow0 ("Key 0 Row", Float) = 0
        _Key1 ("Key 1 (rgb albedo, a metallic)", Color) = (0.15, 0.13, 0.12, 0)
        _KeyRow1 ("Key 1 Row", Float) = 4
        _Key2 ("Key 2 (rgb albedo, a metallic)", Color) = (0.8, 0.8, 0.8, 0)
        _KeyRow2 ("Key 2 Row", Float) = 6
        _Key3 ("Key 3 (rgb albedo, a metallic)", Color) = (0.35, 0.33, 0.31, 0)
        _KeyRow3 ("Key 3 Row", Float) = 1
        _Key4 ("Key 4 (rgb albedo, a metallic)", Color) = (0, 0, 0, 0)
        _KeyRow4 ("Key 4 Row", Float) = 0
        _Key5 ("Key 5 (rgb albedo, a metallic)", Color) = (0, 0, 0, 0)
        _KeyRow5 ("Key 5 Row", Float) = 0
        _AlbedoDetail ("Albedo Brightness Detail", Range(0, 1)) = 0.35

        [Header(Lighting)]
        _Exposure ("Exposure", Range(0, 3)) = 1
        _Ambient ("Ambient Level", Range(0, 1)) = 0.12
        _Wrap ("Light Wrap", Range(0, 1)) = 0.15
        _RimStrength ("Rim Strength", Range(0, 1)) = 0.15
        _RimPower ("Rim Power", Range(0.5, 8)) = 4
        _SpecStrength ("Specular Strength", Range(0, 1)) = 0.35
        _SpecPower ("Specular Power", Range(2, 128)) = 24
        [Toggle] _SpecFromMetallic ("Mask Specular By Metallic Map", Float) = 0

        [Header(Cavity)]
        [Enum(None,0,VertexColorG,1,OcclusionMap,2)] _CavitySource ("Cavity Source", Float) = 0
        [NoScaleOffset] _OcclusionMap ("Occlusion Map", 2D) = "white" {}
        _CavityStrength ("Cavity Strength", Range(0, 1)) = 0.5

        [Header(Grunge)]
        _GrungeTex ("Grunge / Crack Texture (tiling used in UV0 mode)", 2D) = "black" {}
        [Enum(UV0,0,RestPoseUV1UV2,1,ObjectSpace,2,WorldSpace,3)] _GrungeCoords ("Grunge Coordinates (World = static scenery only)", Float) = 0
        _GrungeScale ("Triplanar Scale (repeats per unit)", Float) = 2
        _GrungeStrength ("Grunge Strength", Range(0, 1)) = 0.3
        _Wear ("Wear Amount", Range(0, 1)) = 1
        [Toggle] _WearFromVertexB ("Multiply Wear By Vertex Colour B", Float) = 0

        [Header(Dither)]
        [NoScaleOffset] _DitherTex ("Blue Noise", 2D) = "gray" {}
        _DitherStrength ("Dither Strength", Range(0, 1)) = 1
        _DitherPixelSize ("Dither Pixel Size", Float) = 1

        [Header(Fog)]
        _FogAmount ("Darkness Fog Amount (0 = sky objects like the moon)", Range(0, 1)) = 1

        [Header(Alpha and Culling)]
        [Toggle] _AlphaClip ("Alpha Clip (hair and tatter cards)", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        [Toggle] _DitherAlpha ("Dithered Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _RampTex_TexelSize;
            float _IdSource;
            float _RampRow;
            float4 _BaseMap_ST;
            float _MetalWeight;
            float _KeyCount;
            float4 _Key0, _Key1, _Key2, _Key3, _Key4, _Key5;
            float _KeyRow0, _KeyRow1, _KeyRow2, _KeyRow3, _KeyRow4, _KeyRow5;
            float _AlbedoDetail;
            float _Exposure;
            float _Ambient;
            float _Wrap;
            float _RimStrength;
            float _RimPower;
            float _SpecStrength;
            float _SpecPower;
            float _SpecFromMetallic;
            float _CavitySource;
            float _CavityStrength;
            float4 _GrungeTex_ST;
            float _GrungeCoords;
            float _GrungeScale;
            float _GrungeStrength;
            float _Wear;
            float _WearFromVertexB;
            float4 _DitherTex_TexelSize;
            float _DitherStrength;
            float _DitherPixelSize;
            float _AlphaClip;
            float _Cutoff;
            float _DitherAlpha;
            float _Cull;
            float _FogAmount;
        CBUFFER_END

        TEXTURE2D(_RampTex);
        TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_MetallicMap);    SAMPLER(sampler_MetallicMap);
        TEXTURE2D(_OcclusionMap);   SAMPLER(sampler_OcclusionMap);
        TEXTURE2D(_GrungeTex);      SAMPLER(sampler_GrungeTex);
        TEXTURE2D(_DitherTex);

        // Globals set at runtime (PaletteSwitcher / LowResCamera). Unset = 0 = use the material's own values.
        TEXTURE2D(_DitherPaletteTex);
        float4 _DitherPaletteSize;   // xy = width, height of the global palette; 0 = disabled
        float _DitherGrainScale;     // multiplies _DitherPixelSize
        TEXTURE2D(_DitherPatternTex);
        float4 _DitherPatternSize;   // xy = size of the global threshold pattern; 0 = use the material's _DitherTex
        float4 _DitherFog;           // x = start distance, y = end distance, z = strength (DitherFog component); unset = off
        float4 _DitherHeightFog;     // x = top, y = bottom, z = strength, w = near fade distance (DitherFog height fog); unset = off
        float4 _DitherDistanceFade;  // x = start distance, y = end distance, z = dither strength left at the end (DitherDistanceFade); unset = off
        float _DitherOff;            // 1 = dither look off (DitherToggle, B key): smooth shading between the palette bands, no dither; unset = on

        // Dither threshold in [0,1) at this screen pixel (in the low-res render target's pixel grid).
        // Blue noise by default; a global pattern (halftone dots, lines, Bayer) replaces it when set.
        float DitherNoise(float2 positionCSxy)
        {
            bool globalPattern = _DitherPatternSize.x > 0.0;
            uint2 size = max(uint2(globalPattern ? _DitherPatternSize.xy : _DitherTex_TexelSize.zw), uint2(1, 1));
            float grain = _DitherPixelSize * ((_DitherGrainScale > 0.0) ? _DitherGrainScale : 1.0);
            uint2 pix = uint2(floor(positionCSxy / max(grain, 1.0))) % size;
            return globalPattern ? LOAD_TEXTURE2D(_DitherPatternTex, pix).r : LOAD_TEXTURE2D(_DitherTex, pix).r;
        }

        // Alpha test shared by all passes. Dithered alpha uses the blue noise as a per-pixel cutoff; with
        // DitherDistanceFade that noise fades with view depth (SV_Position.w), so far mist and waterfalls get
        // clean edges instead of salt-and-pepper. View depth is the same in the depth and colour passes.
        void ClipAlpha(float2 uv, float4 positionCS)
        {
            if (_AlphaClip > 0.5)
            {
                float a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a;
                float amount = 0.8;
                if (_DitherDistanceFade.y > _DitherDistanceFade.x)
                    amount *= lerp(1.0, _DitherDistanceFade.z, saturate((positionCS.w - _DitherDistanceFade.x) / (_DitherDistanceFade.y - _DitherDistanceFade.x)));
                float cutoff = (_DitherAlpha > 0.5 && _DitherOff < 0.5) ? lerp(_Cutoff, DitherNoise(positionCS.xy), amount) : _Cutoff;
                clip(a - cutoff);
            }
        }

        // Distance LOD cross-fade for instanced scatter (AbyssScatterRenderer). Per draw call, unset = 0 = off.
        float4 _LodFade;          // x..y: fade-in band, z..w: fade-out band (m from _DitherLodCamPos to the instance origin)
        float4 _DitherLodCamPos;  // xyz = camera position the bands are measured from (global)

        // Per-instance fade state, computed in the vertex shader: x = fade-in t (pixel kept if noise < x),
        // y = fade-out t (kept if noise >= y). Two LODs sharing a band use opposite tests, so every pixel
        // is drawn by exactly one of them while they swap.
        float2 LodFadeState()
        {
            if (_LodFade.w <= 0.0) return float2(1.0, 0.0);
            float d = distance(UNITY_MATRIX_M._m03_m13_m23, _DitherLodCamPos.xyz);
            float tin = (_LodFade.y > _LodFade.x) ? saturate((d - _LodFade.x) / (_LodFade.y - _LodFade.x)) : 1.0;
            float tout = (_LodFade.w > _LodFade.z) ? saturate((d - _LodFade.z) / (_LodFade.w - _LodFade.z)) : 0.0;
            return float2(tin, tout);
        }

        bool LodHidden(float2 state) { return state.x <= 0.0 || state.y >= 1.0; }

        void ClipLod(float2 state, float2 positionCSxy)
        {
            if (state.x >= 1.0 && state.y <= 0.0) return;
            float n = DitherNoise(positionCSxy);
            clip(state.x - n - 1e-5);
            clip(n - state.y);
        }
        ENDHLSL

        // ------------------------------------------------------------------ Forward
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 color      : COLOR;
                float2 uv0        : TEXCOORD0;
                float2 uv1        : TEXCOORD1; // rest-pose xy (Blender UV map 2)
                float2 uv2        : TEXCOORD2; // rest-pose z  (Blender UV map 3)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float3 grungePos  : TEXCOORD2;
                float3 normalOS   : TEXCOORD3;
                float2 uv0        : TEXCOORD4;
                float4 color      : TEXCOORD5;
                float2 lodFade    : TEXCOORD6;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.normalOS = input.normalOS;
                o.uv0 = input.uv0;
                o.color = input.color;
                // Rest-pose position does not move with skinning, so grunge does not swim.
                // World space suits static scenery: scaled and rotated blocks share one continuous pattern.
                o.grungePos = (_GrungeCoords > 2.5) ? pos.positionWS
                            : (_GrungeCoords > 1.5) ? input.positionOS.xyz
                            : float3(input.uv1, input.uv2.x);
                o.lodFade = LodFadeState();
                if (LodHidden(o.lodFade)) o.positionCS = float4(2.0, 2.0, 2.0, 1.0); // outside the clip volume: culled
                return o;
            }

            float TriplanarGrunge(float3 p, float3 n)
            {
                float3 w = pow(abs(n), 4.0);
                w /= max(w.x + w.y + w.z, 1e-4);
                p *= _GrungeScale;
                float gx = SAMPLE_TEXTURE2D(_GrungeTex, sampler_GrungeTex, p.zy).r;
                float gy = SAMPLE_TEXTURE2D(_GrungeTex, sampler_GrungeTex, p.xz).r;
                float gz = SAMPLE_TEXTURE2D(_GrungeTex, sampler_GrungeTex, p.xy).r;
                return gx * w.x + gy * w.y + gz * w.z;
            }

            float LightTerm(Light light, float3 N, float3 V, float specMask)
            {
                float energy = Luminance(light.color) * light.distanceAttenuation * light.shadowAttenuation;
                float ndl = dot(N, light.direction);
                float diffuse = saturate((ndl + _Wrap) / (1.0 + _Wrap));
                float3 H = SafeNormalize(light.direction + V);
                float spec = pow(saturate(dot(N, H)), _SpecPower) * _SpecStrength * specMask * step(0.0, ndl);
                return (diffuse + spec) * energy;
            }

            half4 Frag(Varyings input, FRONT_FACE_TYPE isFrontFace : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                ClipLod(input.lodFade, input.positionCS.xy);
                float2 uv = TRANSFORM_TEX(input.uv0, _BaseMap);
                ClipAlpha(uv, input.positionCS);

                // Double-sided (Cull Off): back faces, like the inside of a helmet, get the flipped normal
                // so they are lit as the inside surface instead of mirroring the outside.
                float3 N = normalize(input.normalWS) * IS_FRONT_VFACE(isFrontFace, 1.0, -1.0);
                float3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);
                bool globalPalette = _DitherPaletteSize.x > 0.0;
                float2 rampSize = globalPalette ? _DitherPaletteSize.xy : _RampTex_TexelSize.zw;
                float rows = max(rampSize.y, 1.0);
                float bands = max(rampSize.x, 1.0);

                // ---- 1. Material ID
                float row = _RampRow;
                float metal = SAMPLE_TEXTURE2D(_MetallicMap, sampler_MetallicMap, uv).r;
                float albedoRatio = 1.0;
                if (_IdSource > 0.5 && _IdSource < 1.5)
                {
                    row = round(input.color.r * rows);
                }
                else if (_IdSource > 1.5)
                {
                    float3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).rgb;
                    float4 keys[6] = { _Key0, _Key1, _Key2, _Key3, _Key4, _Key5 };
                    float keyRows[6] = { _KeyRow0, _KeyRow1, _KeyRow2, _KeyRow3, _KeyRow4, _KeyRow5 };
                    float best = 1e9;
                    float bestLum = 0.5;
                    [unroll] for (int i = 0; i < 6; i++)
                    {
                        if (i < (int)_KeyCount)
                        {
                            float3 d = albedo - keys[i].rgb;
                            float dm = metal - keys[i].a;
                            float dist = dot(d, d) + _MetalWeight * dm * dm;
                            if (dist < best) { best = dist; row = keyRows[i]; bestLum = Luminance(keys[i].rgb); }
                        }
                    }
                    // Keep some of the painted detail as brightness variation relative to the matched key.
                    albedoRatio = lerp(1.0, clamp(Luminance(albedo) / max(bestLum, 0.02), 0.0, 2.0), _AlbedoDetail);
                }
                row = clamp(row, 0.0, rows - 1.0);

                // ---- 2. Light value (brightness only; light colour is ignored, the palette decides colour)
                float specMask = lerp(1.0, metal, _SpecFromMetallic);
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord, input.positionWS, half4(1, 1, 1, 1));
                float v = LightTerm(mainLight, N, V, specMask);

                #if defined(_ADDITIONAL_LIGHTS)
                {
                    InputData inputData = (InputData)0;
                    inputData.positionWS = input.positionWS;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    #if USE_CLUSTER_LIGHT_LOOP
                    [loop] for (uint li = 0; li < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); li++)
                    {
                        v += LightTerm(GetAdditionalLight(li, input.positionWS, half4(1, 1, 1, 1)), N, V, specMask);
                    }
                    #endif
                    LIGHT_LOOP_BEGIN(lightCount)
                        v += LightTerm(GetAdditionalLight(lightIndex, input.positionWS, half4(1, 1, 1, 1)), N, V, specMask);
                    LIGHT_LOOP_END
                }
                #endif

                float ambient = _Ambient;
                #if defined(_SCREEN_SPACE_OCCLUSION)
                    AmbientOcclusionFactor ssao = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(input.positionCS));
                    ambient *= ssao.indirectAmbientOcclusion;
                    v *= ssao.directAmbientOcclusion;
                #endif

                float rim = pow(1.0 - saturate(dot(N, V)), _RimPower) * _RimStrength;
                v = (ambient + v * (1.0 - _Ambient) + rim) * _Exposure * albedoRatio;

                // ---- 3. Cavity + grunge (cracks become shading bands, not painted lines)
                float cavity = 1.0;
                if (_CavitySource > 0.5 && _CavitySource < 1.5) cavity = input.color.g;
                else if (_CavitySource > 1.5) cavity = SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, uv).r;
                v -= (1.0 - cavity) * _CavityStrength;

                float grunge = (_GrungeCoords < 0.5)
                    ? SAMPLE_TEXTURE2D(_GrungeTex, sampler_GrungeTex, TRANSFORM_TEX(input.uv0, _GrungeTex)).r
                    : TriplanarGrunge(input.grungePos, normalize((_GrungeCoords > 2.5) ? input.normalWS : input.normalOS));
                float wear = _Wear * ((_WearFromVertexB > 0.5) ? input.color.b : 1.0);
                v -= grunge * wear * _GrungeStrength;

                // Darkness fog: distance pushes brightness towards band 0 (the shared darkest colour),
                // so far scenery becomes dark silhouettes and the palette stays intact.
                if (_DitherFog.y > _DitherFog.x)
                {
                    float d = distance(GetCameraPositionWS(), input.positionWS);
                    float f = saturate((d - _DitherFog.x) / (_DitherFog.y - _DitherFog.x)) * _DitherFog.z * _FogAmount;
                    v *= 1.0 - f;
                }
                // Height fog: everything below a level sinks into darkness (the Abyss), except right next to the camera.
                if (_DitherHeightFog.z > 0.0)
                {
                    float dh = distance(GetCameraPositionWS(), input.positionWS);
                    float hf = saturate((_DitherHeightFog.x - input.positionWS.y) / (_DitherHeightFog.x - _DitherHeightFog.y));
                    v *= 1.0 - hf * _DitherHeightFog.z * _FogAmount * saturate(dh / _DitherHeightFog.w);
                }

                // ---- 4 + 5. Quantize with blue-noise dither, then ramp lookup
                // Far surfaces get less dither (DitherDistanceFade): distant detail turns into flat bands
                // instead of salt-and-pepper noise.
                float ditherAmount = _DitherStrength;
                if (_DitherDistanceFade.y > _DitherDistanceFade.x)
                {
                    float dd = distance(GetCameraPositionWS(), input.positionWS);
                    ditherAmount *= lerp(1.0, _DitherDistanceFade.z, saturate((dd - _DitherDistanceFade.x) / (_DitherDistanceFade.y - _DitherDistanceFade.x)));
                }
                float n = 0.5 + (DitherNoise(input.positionCS.xy) - 0.5) * ditherAmount;
                float k = clamp(floor(saturate(v) * (bands - 1.0) + n), 0.0, bands - 1.0);
                // Row 0 is the top row of the image; textures are stored bottom-up.
                int2 texel = int2(k, rows - 1.0 - row);
                half3 col = globalPalette ? LOAD_TEXTURE2D(_DitherPaletteTex, texel).rgb
                                          : LOAD_TEXTURE2D(_RampTex, texel).rgb;
                if (_DitherOff > 0.5)
                {
                    // Dither look off: blend smoothly between the two nearest bands instead.
                    float x = saturate(v) * (bands - 1.0);
                    int2 t0 = int2(floor(x), texel.y), t1 = int2(min(floor(x) + 1.0, bands - 1.0), texel.y);
                    half3 c0 = globalPalette ? LOAD_TEXTURE2D(_DitherPaletteTex, t0).rgb : LOAD_TEXTURE2D(_RampTex, t0).rgb;
                    half3 c1 = globalPalette ? LOAD_TEXTURE2D(_DitherPaletteTex, t1).rgb : LOAD_TEXTURE2D(_RampTex, t1).rgb;
                    col = lerp(c0, c1, frac(x));
                }
                return half4(col, 1.0);
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------ Shadows
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv0        : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float2 lodFade    : TEXCOORD1;
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                o.positionCS = ApplyShadowClamping(positionCS);
                o.uv = TRANSFORM_TEX(input.uv0, _BaseMap);
                o.lodFade = LodFadeState();
                if (LodHidden(o.lodFade)) o.positionCS = float4(2.0, 2.0, 2.0, 1.0);
                return o;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                ClipLod(input.lodFade, input.positionCS.xy);
                ClipAlpha(input.uv, input.positionCS);
                return 0;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------ Depth
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv0        : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float2 lodFade    : TEXCOORD1;
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = TRANSFORM_TEX(input.uv0, _BaseMap);
                o.lodFade = LodFadeState();
                if (LodHidden(o.lodFade)) o.positionCS = float4(2.0, 2.0, 2.0, 1.0);
                return o;
            }

            half DepthFrag(Varyings input) : SV_Target
            {
                ClipLod(input.lodFade, input.positionCS.xy);
                ClipAlpha(input.uv, input.positionCS);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------ Depth + normals (SSAO)
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv0        : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float2 uv         : TEXCOORD1;
                float2 lodFade    : TEXCOORD2;
            };

            Varyings DNVert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.uv = TRANSFORM_TEX(input.uv0, _BaseMap);
                o.lodFade = LodFadeState();
                if (LodHidden(o.lodFade)) o.positionCS = float4(2.0, 2.0, 2.0, 1.0);
                return o;
            }

            half4 DNFrag(Varyings input, FRONT_FACE_TYPE isFrontFace : FRONT_FACE_SEMANTIC) : SV_Target
            {
                ClipLod(input.lodFade, input.positionCS.xy);
                ClipAlpha(input.uv, input.positionCS);
                float3 normalWS = normalize(input.normalWS) * IS_FRONT_VFACE(isFrontFace, 1.0, -1.0);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = saturate(PackNormalOctQuadEncode(normalWS) * 0.5 + 0.5);
                    return half4(PackFloat2To888(oct), 0.0);
                #else
                    return half4(normalWS, 0.0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
