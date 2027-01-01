Shader "StylizedLasers/URP_LaserBeam"
{
    Properties
    {
        _MainTex ("Beam Streak Texture", 2D) = "white" {}
        _NoiseTex ("Flow Noise Texture", 2D) = "gray" {}
        [HDR] _CoreColor ("Hot Vein Color (HDR)", Color) = (2.2, 3.0, 4.5, 1.0)
        [HDR] _GlowColor ("Deep Aura Color (HDR)", Color) = (0.14, 0.35, 3.8, 1.0)
        _BeamLength ("Beam Length (m)", Float) = 10.0
        _TileDensity ("Tile Density (per m)", Float) = 0.35
        _ScrollSpeed ("Scroll Speed", Float) = 3.2
        _NoiseSpeed ("Noise Speed", Float) = 2.0
        _DistortAmount ("UV Distort Amount", Float) = 0.22
        _EdgePower ("Edge Falloff Power", Float) = 1.4
        _Contrast ("Streak Erosion Contrast", Float) = 1.85
        _CoreTightness ("Core Threshold", Range(0.2, 0.95)) = 0.68
        _BaseFloor ("Base Continuous Floor", Range(0, 0.5)) = 0.04
        _Intensity ("Intensity", Range(0, 2)) = 1.0
        _EndFade ("Start/End Soft Fade", Range(0, 0.2)) = 0.025
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "LaserBeamAdditive"
            Blend One One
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
                float4 _NoiseTex_ST;
                float4 _CoreColor;
                float4 _GlowColor;
                float _BeamLength;
                float _TileDensity;
                float _ScrollSpeed;
                float _NoiseSpeed;
                float _DistortAmount;
                float _EdgePower;
                float _Contrast;
                float _CoreTightness;
                float _BaseFloor;
                float _Intensity;
                float _EndFade;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                OUT.color = IN.color;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float t = _Time.y;
                float lenScale = max(0.35, _BeamLength * _TileDensity);

                // Dual gentle scrolling noise for organic flowing energy without choppy blotches
                float2 nUV1 = float2(IN.uv.x * lenScale * 0.42 - t * _NoiseSpeed, IN.uv.y * 1.15 + t * 0.14);
                float2 nUV2 = float2(IN.uv.x * lenScale * 0.95 - t * (_NoiseSpeed * 1.35), IN.uv.y * 1.65 - t * 0.22);
                float n1 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, nUV1).r;
                float n2 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, nUV2).r;
                float turb = n1 * 0.62 + n2 * 0.38;

                // Subtle transverse ripple keeps streaks long, sleek, and razor-sharp
                float distort = (turb - 0.5) * _DistortAmount;
                float2 uvA = float2(IN.uv.x * lenScale - t * _ScrollSpeed, saturate(IN.uv.y + distort));
                float2 uvB = float2(IN.uv.x * lenScale * 1.32 - t * (_ScrollSpeed * 1.28) + 0.37,
                                    saturate(1.0 - IN.uv.y - distort * 0.72));
                float sA = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvA).r;
                float sB = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvB).r;

                // Sleek crossed energy ribbons with smooth long-wave modulation (no speckled holes!)
                float raw = max(sA, sB * 0.84) * (0.68 + turb * 0.62) + (sA * sB) * 0.62;
                float packetGate = lerp(1.0, smoothstep(0.05, 0.72, n1 * 0.65 + sA * 0.55), saturate((_Contrast - 0.95) * 0.65));
                float energy = pow(saturate(raw * (0.72 + packetGate * 0.48)), _Contrast);

                // Smooth Gaussian-like transverse falloff so outer borders melt invisibly into zero
                float vDist = saturate(abs((IN.uv.y + distort * 0.24) * 2.0 - 1.0));
                float env = pow(saturate(1.0 - vDist * vDist), _EdgePower);
                float softEdge = smoothstep(1.0, 0.18, vDist);

                // White-hot core stays tightly locked inside the beam center ribbon
                float hotMask = smoothstep(_CoreTightness, min(0.995, _CoreTightness + 0.22), energy * (0.45 + 0.85 * env)) * softEdge;
                float auraMask = env * softEdge * (_BaseFloor + energy * 1.55);

                // Soft start/end taper blending cleanly into muzzle & impact flares
                float endMask = smoothstep(0.0, max(0.001, _EndFade), IN.uv.x)
                              * smoothstep(1.0, 1.0 - max(0.001, _EndFade), IN.uv.x);

                float3 col = _GlowColor.rgb * auraMask + _CoreColor.rgb * (hotMask * 1.25);
                float a = endMask * _Intensity * IN.color.a;
                return half4(col * a, saturate(max(auraMask, hotMask) * a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
