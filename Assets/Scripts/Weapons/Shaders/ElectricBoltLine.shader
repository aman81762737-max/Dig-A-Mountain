Shader "DigAMountain/ElectricBoltLine"
{
    Properties
    {
        [HDR] _CoreColor("Core Color", Color) = (2.2, 3.4, 5.2, 1)
        [HDR] _GlowColor("Outer Glow Color", Color) = (0.12, 0.65, 3.8, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+20"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _CoreColor;
                half4 _GlowColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // LineRenderer UV.y runs 0..1 across ribbon width -> white-hot center, electric blue halo!
                float d = abs(input.uv.y * 2.0 - 1.0);
                float core = saturate(1.0 - smoothstep(0.0, 0.34, d));
                float halo = pow(saturate(1.0 - d), 1.8);
                half3 col = _GlowColor.rgb * halo + _CoreColor.rgb * core;
                half alpha = saturate(input.color.a * halo);
                return half4(col * input.color.rgb * alpha, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
