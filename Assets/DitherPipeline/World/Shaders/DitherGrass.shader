// GPU grass in the RampLit style: blades are built in the vertex shader from a StructuredBuffer
// (filled by GrassScatter.compute) and drawn with one indirect call. Lighting, darkness fog,
// dither and palette lookup follow DitherPipeline/RampLit so the grass matches everything else.
Shader "DitherPipeline/RampGrass"
{
    Properties
    {
        [NoScaleOffset] _RampTex ("Ramp Atlas", 2D) = "white" {}
        _RampRow ("Ramp Row", Float) = 1
        [NoScaleOffset] _DitherTex ("Blue Noise", 2D) = "gray" {}
        _DitherStrength ("Dither Strength", Range(0, 1)) = 1
        _DitherPixelSize ("Dither Pixel Size", Float) = 1
        _Exposure ("Exposure", Range(0, 3)) = 1
        _Ambient ("Ambient Level", Range(0, 1)) = 0.18
        _Wrap ("Light Wrap", Range(0, 1)) = 0.5
        _BaseDarken ("Base Darkening", Range(0, 1)) = 0.45
        _TintVariation ("Tint Variation", Range(0, 1)) = 0.3
        _WindStrength ("Wind Strength", Range(0, 1)) = 0.25
        _WindFrequency ("Wind Frequency", Float) = 1.6
        _FogAmount ("Darkness Fog Amount", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _RampTex_TexelSize;
            float _RampRow;
            float4 _DitherTex_TexelSize;
            float _DitherStrength;
            float _DitherPixelSize;
            float _Exposure;
            float _Ambient;
            float _Wrap;
            float _BaseDarken;
            float _TintVariation;
            float _WindStrength;
            float _WindFrequency;
            float _FogAmount;
        CBUFFER_END

        TEXTURE2D(_RampTex);
        TEXTURE2D(_DitherTex);
        TEXTURE2D(_DitherPaletteTex);
        float4 _DitherPaletteSize;
        float _DitherGrainScale;
        TEXTURE2D(_DitherPatternTex);
        float4 _DitherPatternSize;
        float4 _DitherFog;
        float4 _DitherHeightFog;     // x = top, y = bottom, z = strength, w = near fade distance (DitherFog height fog); unset = off
        float4 _DitherDistanceFade;  // x = start, y = end distance, z = dither strength left at the end (DitherDistanceFade); unset = off
        float _DitherOff;            // 1 = dither look off (DitherToggle, B key): smooth shading between the palette bands, no dither; unset = on

        struct Blade
        {
            float3 position;
            float yaw;
            float height;
            float width;
            float lean;
            float tint;
        };
        StructuredBuffer<Blade> _Blades;

        // 3 segments: two quads and a tip triangle. x = side (-1, 0, 1), y = level (0..3).
        static const float2 kBlade[15] =
        {
            float2(-1, 0), float2(1, 0), float2(-1, 1),   float2(1, 0), float2(1, 1), float2(-1, 1),
            float2(-1, 1), float2(1, 1), float2(-1, 2),   float2(1, 1), float2(1, 2), float2(-1, 2),
            float2(-1, 2), float2(1, 2), float2(0, 3)
        };

        void BladeVertex(uint vertexID, uint instanceID, out float3 positionWS, out float3 normalWS, out float t, out float tint)
        {
            Blade b = _Blades[instanceID];
            float2 v = kBlade[vertexID % 15];
            t = v.y / 3.0;
            tint = b.tint;
            float s, c;
            sincos(b.yaw, s, c);
            float3 right = float3(c, 0, s);
            float3 fwd = float3(-s, 0, c);
            float wind = sin(_Time.y * _WindFrequency + b.position.x * 0.35 + b.position.z * 0.27 + b.tint * 6.2831) * _WindStrength;
            float bend = (b.lean + wind) * t * t * b.height;
            float halfW = b.width * 0.5 * (1.0 - t * 0.85);
            positionWS = b.position + right * v.x * halfW + float3(0, t * b.height, 0) + fwd * bend
                       + float3(wind, 0, wind * 0.5) * t * t * b.height * 0.5;
            // Mostly-up normal: grass is lit like the ground it covers.
            normalWS = normalize(float3(0, 1, 0) + fwd * 0.35);
        }

        float DitherNoise(float2 positionCSxy)
        {
            bool globalPattern = _DitherPatternSize.x > 0.0;
            uint2 size = max(uint2(globalPattern ? _DitherPatternSize.xy : _DitherTex_TexelSize.zw), uint2(1, 1));
            float grain = _DitherPixelSize * ((_DitherGrainScale > 0.0) ? _DitherGrainScale : 1.0);
            uint2 pix = uint2(floor(positionCSxy / max(grain, 1.0))) % size;
            return globalPattern ? LOAD_TEXTURE2D(_DitherPatternTex, pix).r : LOAD_TEXTURE2D(_DitherTex, pix).r;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 tt         : TEXCOORD2; // x = height along blade, y = tint
            };

            Varyings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings o;
                float t, tint;
                BladeVertex(vertexID, instanceID, o.positionWS, o.normalWS, t, tint);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.tt = float2(t, tint);
                return o;
            }

            float LightTerm(Light light, float3 N)
            {
                float energy = Luminance(light.color) * light.distanceAttenuation * light.shadowAttenuation;
                return saturate((dot(N, light.direction) + _Wrap) / (1.0 + _Wrap)) * energy;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 N = normalize(input.normalWS);
                bool globalPalette = _DitherPaletteSize.x > 0.0;
                float2 rampSize = globalPalette ? _DitherPaletteSize.xy : _RampTex_TexelSize.zw;
                float rows = max(rampSize.y, 1.0);
                float bands = max(rampSize.x, 1.0);

                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord, input.positionWS, half4(1, 1, 1, 1));
                float v = LightTerm(mainLight, N);

                #if defined(_ADDITIONAL_LIGHTS)
                {
                    InputData inputData = (InputData)0;
                    inputData.positionWS = input.positionWS;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    #if USE_CLUSTER_LIGHT_LOOP
                    [loop] for (uint li = 0; li < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); li++)
                    {
                        v += LightTerm(GetAdditionalLight(li, input.positionWS, half4(1, 1, 1, 1)), N);
                    }
                    #endif
                    LIGHT_LOOP_BEGIN(lightCount)
                        v += LightTerm(GetAdditionalLight(lightIndex, input.positionWS, half4(1, 1, 1, 1)), N);
                    LIGHT_LOOP_END
                }
                #endif

                v = (_Ambient + v * (1.0 - _Ambient)) * _Exposure;
                v *= lerp(_BaseDarken, 1.0, input.tt.x);                       // darker at the roots
                v *= 1.0 + (input.tt.y - 0.5) * _TintVariation;                // per-blade variation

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

                float ditherAmount = _DitherStrength;
                if (_DitherDistanceFade.y > _DitherDistanceFade.x)
                    ditherAmount *= lerp(1.0, _DitherDistanceFade.z, saturate((distance(GetCameraPositionWS(), input.positionWS) - _DitherDistanceFade.x) / (_DitherDistanceFade.y - _DitherDistanceFade.x)));
                float n = 0.5 + (DitherNoise(input.positionCS.xy) - 0.5) * ditherAmount;
                float k = clamp(floor(saturate(v) * (bands - 1.0) + n), 0.0, bands - 1.0);
                float row = clamp(_RampRow, 0.0, rows - 1.0);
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

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            float4 DepthVert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID) : SV_POSITION
            {
                float3 p, n; float t, tint;
                BladeVertex(vertexID, instanceID, p, n, t, tint);
                return TransformWorldToHClip(p);
            }

            half DepthFrag(float4 positionCS : SV_POSITION) : SV_Target
            {
                return positionCS.z;
            }
            ENDHLSL
        }
    }
    FallBack Off
}
