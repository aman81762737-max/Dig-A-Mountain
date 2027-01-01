Shader "DigAMountain/SurfaceLightningOverlay"
{
    Properties
    {
        _OriginWS("Origin World Position", Vector) = (0, 0, 0, 1)
        _SpreadRadius("Spread Radius", Float) = 2.0
        _EdgeWidth("Edge Width", Float) = 0.4
        _ChargeProgress("Charge Progress", Range(0, 1)) = 0
        _Coverage("Full Coverage", Range(0, 1)) = 0
        _CoreColor("Core Color", Color) = (1.6, 2.8, 4.5, 1)
        _GlowColor("Glow Color", Color) = (0.10, 0.72, 3.6, 1)
        _VeinScale("Vein Noise Scale", Float) = 3.2
        _VeinThreshold("Vein Thinness", Range(0.01, 0.25)) = 0.085
        _BaseMap("Alpha Cutout Map", 2D) = "white" {}
        _AlphaClip("Use Alpha Clip", Float) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+12"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Back
            Offset -2, -2

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _OriginWS;
                float4 _BaseMap_ST;
                float _SpreadRadius;
                float _EdgeWidth;
                float _ChargeProgress;
                float _Coverage;
                half4 _CoreColor;
                half4 _GlowColor;
                float _VeinScale;
                float _VeinThreshold;
                float _AlphaClip;
                float _Cutoff;
            CBUFFER_END

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
            };

            float Hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float Noise3D(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);

                float n000 = Hash31(i);
                float n100 = Hash31(i + float3(1, 0, 0));
                float n010 = Hash31(i + float3(0, 1, 0));
                float n110 = Hash31(i + float3(1, 1, 0));
                float n001 = Hash31(i + float3(0, 0, 1));
                float n101 = Hash31(i + float3(1, 0, 1));
                float n011 = Hash31(i + float3(0, 1, 1));
                float n111 = Hash31(i + float3(1, 1, 1));

                return lerp(
                    lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
                    lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y),
                    f.z);
            }

            // Sharp crackling ridge = lightning vein!
            float RidgeLightning(float3 p)
            {
                float w1 = Noise3D(p * 1.15 + float3(1.7, 9.2, 4.3));
                float w2 = Noise3D(p * 1.15 + float3(8.3, 2.8, 6.1));
                float3 warped = p + (float3(w1, w2, w1 - w2) - 0.5) * 1.4;
                float n = Noise3D(warped);
                return abs(n - 0.5) * 2.0; // 0 right along crack ridge
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz) + normalWS * 0.014;
                output.positionWS = posWS;
                output.normalWS = normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.positionCS = TransformWorldToHClip(posWS);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // Respect alpha-cutout foliage silhouettes so leaf cards NEVER turn into glowing white boxes!
                if (_AlphaClip > 0.5)
                {
                    half texA = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a;
                    clip(texA - _Cutoff);
                }

                float dist = distance(input.positionWS, _OriginWS.xyz);
                float radius = max(_SpreadRadius, 0.05);
                float spreadMask = 1.0 - smoothstep(radius - max(_EdgeWidth, 0.05), radius, dist);
                if (spreadMask <= 0.001)
                    discard;

                // Partial patchy islands for non-trees; _Coverage -> 1.0 wraps the WHOLE tree before exploding!
                float patchNoise = Noise3D(input.positionWS * 1.15 + float3(0, _Time.y * 0.35, 0));
                float partialMask = lerp(smoothstep(0.26, 0.54, patchNoise), 1.0, saturate(_Coverage));

                // Faster jitter flicker as charge nears 1.0
                float jitterRate = lerp(6.0, 28.0, _ChargeProgress);
                float tick = floor(_Time.y * jitterRate);
                float3 drift = float3(tick * 0.37, tick * -0.23, tick * 0.51);

                float3 sampleP = input.positionWS * _VeinScale + drift * 0.09;
                float r1 = RidgeLightning(sampleP);
                float r2 = RidgeLightning(sampleP * 2.15 + float3(5.2, 1.3, 9.7));

                float thresh = max(_VeinThreshold, 0.085) * lerp(0.95, 1.45, _ChargeProgress);
                float veinA = 1.0 - smoothstep(0.0, thresh, r1);
                float veinB = 1.0 - smoothstep(0.0, thresh * 0.72, r2);
                float veins = max(pow(veinA, 0.95), pow(veinB, 1.05) * 0.9);

                // Controlled epicenter glow + subtle electric blue edge aura (NO blinding white-out!)
                float coreSpot = exp(-dist * 2.4) * (0.35 + 0.55 * _ChargeProgress);
                float treeAura = saturate(_Coverage) * (0.04 + 0.14 * _ChargeProgress) * spreadMask;

                // Strobing instability spike during final charge-up phase
                float strobe = 1.0;
                if (_ChargeProgress > 0.45)
                {
                    float u = (_ChargeProgress - 0.45) / 0.55;
                    strobe = 0.88 + u * 1.15 * (0.55 + 0.45 * sin(_Time.y * lerp(18.0, 62.0, u)));
                }

                float mask = saturate(veins * partialMask * spreadMask + coreSpot * 0.55 + treeAura);
                if (mask <= 0.002)
                    discard;

                float coreMix = smoothstep(0.45, 0.88, veins * partialMask) * spreadMask;
                half3 col = lerp(_GlowColor.rgb, _CoreColor.rgb, saturate(coreMix + coreSpot * 0.45));
                float boost = lerp(0.95, 1.85, _ChargeProgress) * strobe;
                return half4(col * mask * boost, mask);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
