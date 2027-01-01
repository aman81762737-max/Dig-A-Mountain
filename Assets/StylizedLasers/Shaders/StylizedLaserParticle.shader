Shader "StylizedLasers/URP_LaserParticle"
{
    Properties
    {
        _MainTex ("Particle Texture", 2D) = "white" {}
        _NoiseTex ("Optional Dissolve Noise", 2D) = "white" {}
        [HDR] _TintColor ("HDR Tint Color", Color) = (1.5, 1.5, 1.5, 1.0)
        _Intensity ("Intensity", Float) = 1.0
        _NoiseScroll ("Noise Scroll Speed", Float) = 1.2
        _NoiseStrength ("Noise Modulation", Range(0, 1)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }

        Pass
        {
            Name "LaserParticleAdditive"
            Blend SrcAlpha One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _TintColor;
                float _Intensity;
                float _NoiseScroll;
                float _NoiseStrength;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
                OUT.color = IN.color;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv);
                float mod = 1.0;
                if (_NoiseStrength > 0.001)
                {
                    float2 nuv = IN.uv * 1.8 + float2(_Time.y * _NoiseScroll, -_Time.y * _NoiseScroll * 0.65);
                    float n = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, nuv).r;
                    mod = lerp(1.0, saturate(n * 1.45), _NoiseStrength);
                }
                float3 rgb = tex.rgb * _TintColor.rgb * IN.color.rgb * (_Intensity * mod);
                float alpha = saturate(tex.a * IN.color.a * mod);
                return half4(rgb, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
