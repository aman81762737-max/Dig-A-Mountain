Shader "DigAMountain/TreeGradientFade"
{
    Properties
    {
        _BaseMap("Base Map", 2D) = "white" {}
        _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _UseColorPalette("Use Color Palette", Float) = 0
        _Primary_Color("Primary Color", Color) = (0, 0, 0, 1)
        _Secondary_Color("Secondary Color", Color) = (0, 0, 0, 1)
        _Tertiary_Color("Tertiary Color", Color) = (0, 0, 0, 1)
        _AlphaClip("Alpha Clip", Float) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        _FadeProgress("Fade Progress", Range(0, 1)) = 0
        _FadeMinY("Fade Minimum Y", Float) = 0
        _FadeMaxY("Fade Maximum Y", Float) = 1
        _CutHeight("Cut Height", Float) = 0
        _FadeRootPositionWS("Fade Root Position", Vector) = (0, 0, 0, 1)
        _FadeRootUpWS("Fade Root Up", Vector) = (0, 1, 0, 0)
        _FadeWidth("Fade Width", Float) = 0.35
        _DistortionAmount("Distortion Amount", Float) = 0
        _GhostStrength("Ghost Strength", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float _UseColorPalette;
                float4 _Primary_Color;
                float4 _Secondary_Color;
                float4 _Tertiary_Color;
                float _AlphaClip;
                float _Cutoff;
                float _FadeProgress;
                float _FadeMinY;
                float _FadeMaxY;
                float _CutHeight;
                float4 _FadeRootPositionWS;
                float4 _FadeRootUpWS;
                float _FadeWidth;
                float _DistortionAmount;
                float _GhostStrength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float rootLocalY : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 positionOS = input.positionOS.xyz;
                float wave = sin(positionOS.y * 3.7 + positionOS.x * 2.1 + _Time.y * 17);
                positionOS.x += wave * _DistortionAmount;
                positionOS.z += cos(positionOS.y * 4.3 + positionOS.z * 1.8 + _Time.y * 14)
                    * _DistortionAmount;

                float3 positionWS = TransformObjectToWorld(positionOS);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionWS = positionWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.rootLocalY = dot(
                    positionWS - _FadeRootPositionWS.xyz,
                    normalize(_FadeRootUpWS.xyz)
                );
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                clip(input.rootLocalY - _CutHeight);
                float width = max(_FadeWidth, 0.001);
                float treeHeight = max(_FadeMaxY - _FadeMinY, 0.001);
                float edge = _FadeMaxY + width -
                    _FadeProgress * (treeHeight + width * 2);
                float gradientAlpha = 1 - smoothstep(
                    edge - width,
                    edge + width,
                    input.rootLocalY
                );
                float cutEdge = smoothstep(
                    _CutHeight,
                    _CutHeight + 0.025,
                    input.rootLocalY
                );

                half4 mask = SAMPLE_TEXTURE2D(
                    _BaseMap,
                    sampler_BaseMap,
                    input.uv
                );
                half3 paletteColor =
                    mask.r * _Primary_Color.rgb +
                    mask.g * _Secondary_Color.rgb +
                    mask.b * _Tertiary_Color.rgb;
                half4 color;
                color.rgb = lerp(
                    mask.rgb * _BaseColor.rgb,
                    paletteColor,
                    saturate(_UseColorPalette)
                );
                color.a = mask.a * _BaseColor.a;
                if (_AlphaClip > 0.5)
                    clip(color.a - _Cutoff);

                // Match URP Lit PBR shadow + back-face + dielectric weighting so the tree NEVER pops light green on fade start!
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                float3 normalWS = normalize(input.normalWS) * (IS_FRONT_VFACE(facing, 1.0, -1.0));
                float ndotl = saturate(dot(normalWS, mainLight.direction));
                float shadow = mainLight.shadowAttenuation * mainLight.distanceAttenuation;
                float3 ambient = SampleSH(normalWS);
                float3 direct = mainLight.color * (ndotl * shadow);
                color.rgb = color.rgb * (ambient + direct) * 0.96;
                color.rgb = MixFog(color.rgb, input.fogFactor);
                color.a *= gradientAlpha * cutEdge * _GhostStrength;
                return color;
            }
            ENDHLSL
        }
    }
}
