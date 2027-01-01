Shader "DigAMountain/TreeDissolve"
{
    Properties
    {
        _BaseMap("Albedo or Colour Mask", 2D) = "white" {}
        _BaseColor("Tint", Color) = (1, 1, 1, 1)
        _UseColorPalette("Use Color Palette", Float) = 0
        _Primary_Color("Primary Color", Color) = (0, 0, 0, 1)
        _Secondary_Color("Secondary Color", Color) = (0, 0, 0, 1)
        _Tertiary_Color("Tertiary Color", Color) = (0, 0, 0, 1)
        [Normal] _BumpMap("Normal", 2D) = "bump" {}
        _BumpScale("Normal Strength", Float) = 1
        _SpecularMap("Specular", 2D) = "black" {}
        _UseSpecularMap("Use Specular Map", Float) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.5
        _AlphaClip("Alpha Clip", Float) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        _Cull("Cull", Float) = 0
        _Dissolve("Dissolve", Range(0, 1)) = 0
        [HDR] _EdgeColor("Edge Color", Color) = (1.5, 0.6, 0.1, 1)
        _EdgeWidth("Edge Width", Range(0, 0.2)) = 0.03
        _NoiseScale("Noise Scale", Float) = 3
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
        }

        Cull [_Cull]

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_BaseMap);     SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);     SAMPLER(sampler_BumpMap);
        TEXTURE2D(_SpecularMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _Primary_Color;
            half4 _Secondary_Color;
            half4 _Tertiary_Color;
            half4 _EdgeColor;
            float _UseColorPalette;
            float _UseSpecularMap;
            float _BumpScale;
            float _Smoothness;
            float _AlphaClip;
            float _Cutoff;
            float _Cull;
            float _Dissolve;
            float _EdgeWidth;
            float _NoiseScale;
        CBUFFER_END

        float DissolveHash(float3 p)
        {
            p = frac(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return frac((p.x + p.y) * p.z);
        }

        float DissolveNoise(float3 p)
        {
            float3 i = floor(p);
            float3 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);

            float bottom = lerp(
                lerp(DissolveHash(i), DissolveHash(i + float3(1, 0, 0)), f.x),
                lerp(DissolveHash(i + float3(0, 1, 0)), DissolveHash(i + float3(1, 1, 0)), f.x),
                f.y);
            float top = lerp(
                lerp(DissolveHash(i + float3(0, 0, 1)), DissolveHash(i + float3(1, 0, 1)), f.x),
                lerp(DissolveHash(i + float3(0, 1, 1)), DissolveHash(i + float3(1, 1, 1)), f.x),
                f.y);
            return lerp(bottom, top, f.z);
        }

        // Object space measured in world units, so the pattern falls with the tree
        float3 DissolveSpace(float3 positionOS)
        {
            float4x4 m = GetObjectToWorldMatrix();
            float3 scale = float3(
                length(float3(m._m00, m._m10, m._m20)),
                length(float3(m._m01, m._m11, m._m21)),
                length(float3(m._m02, m._m12, m._m22)));
            return positionOS * scale;
        }

        // Removes cut-out and dissolved pixels, returns the distance to the burning edge
        float ClipPixel(float2 uv, float3 noisePos)
        {
            half alpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a;
            if (_AlphaClip > 0.5)
                clip(alpha - _Cutoff);

            float edge = DissolveNoise(noisePos * _NoiseScale) * 0.998 + 0.001 - _Dissolve;
            clip(edge);
            return edge;
        }

        struct ClipAttributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
        };

        struct ClipVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 noisePos : TEXCOORD1;
            float3 normalWS : TEXCOORD2;
        };

        ClipVaryings ClipVert(ClipAttributes input)
        {
            ClipVaryings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            output.noisePos = DissolveSpace(input.positionOS.xyz);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            return output;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _FORWARD_PLUS _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog

            #define _SPECULAR_SETUP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 noisePos : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float3 normalWS : TEXCOORD3;
                float3 tangentWS : TEXCOORD4;
                float3 bitangentWS : TEXCOORD5;
                float fogFactor : TEXCOORD6;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs positions = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normals = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                output.positionCS = positions.positionCS;
                output.positionWS = positions.positionWS;
                output.normalWS = normals.normalWS;
                output.tangentWS = normals.tangentWS;
                output.bitangentWS = normals.bitangentWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.noisePos = DissolveSpace(input.positionOS.xyz);
                output.fogFactor = ComputeFogFactor(positions.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float edge = ClipPixel(input.uv, input.noisePos);
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);

                // Same colouring as the saw fade: R, G and B each take one palette colour
                half3 palette = tex.r * _Primary_Color.rgb
                              + tex.g * _Secondary_Color.rgb
                              + tex.b * _Tertiary_Color.rgb;

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = _UseColorPalette > 0.5 ? palette : tex.rgb * _BaseColor.rgb;
                // Like the tree shader: the specular map's alpha scales the smoothness.
                // Without this the back of a leaf mirrors the sky and turns white
                half4 shine = _UseSpecularMap > 0.5
                    ? SAMPLE_TEXTURE2D(_SpecularMap, sampler_BaseMap, input.uv)
                    : half4(0.04, 0.04, 0.04, 1);
                surfaceData.specular = shine.rgb;
                surfaceData.smoothness = _Smoothness * shine.a;
                surfaceData.occlusion = 1;
                surfaceData.alpha = 1;

                float glow = 1.0 - smoothstep(0.0, max(_EdgeWidth, 0.0001), edge);
                surfaceData.emission = _EdgeColor.rgb * glow * saturate(_Dissolve * 20.0);

                half3 normalTS = UnpackNormalScale(
                    SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv), _BumpScale);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = NormalizeNormalPerPixel(TransformTangentToWorld(
                    normalTS, half3x3(input.tangentWS, input.bitangentWS, input.normalWS)));
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.bakedGI = SampleSH(inputData.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                inputData.vertexLighting = VertexLighting(input.positionWS, inputData.normalWS);
            #endif

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, input.fogFactor);
                return half4(color.rgb, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            ClipVaryings Vert(ClipAttributes input)
            {
                ClipVaryings output = ClipVert(input);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirection = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirection = _LightDirection;
            #endif
                output.positionCS = TransformWorldToHClip(
                    ApplyShadowBias(positionWS, output.normalWS, lightDirection));
            #if UNITY_REVERSED_Z
                output.positionCS.z = min(output.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                output.positionCS.z = max(output.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return output;
            }

            half4 Frag(ClipVaryings input) : SV_Target
            {
                ClipPixel(input.uv, input.noisePos);
                return 0;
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
            #pragma vertex ClipVert
            #pragma fragment Frag

            half Frag(ClipVaryings input) : SV_Target
            {
                ClipPixel(input.uv, input.noisePos);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma vertex ClipVert
            #pragma fragment Frag

            half4 Frag(ClipVaryings input) : SV_Target
            {
                ClipPixel(input.uv, input.noisePos);
                return half4(normalize(input.normalWS), 0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
