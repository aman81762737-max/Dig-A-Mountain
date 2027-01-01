Shader "DigAMountain/TreeBurnMarkOverlay"
{
    Properties
    {
        _Heat("Ember Heat", Range(0, 1)) = 1
        _CharColor("Charred Bark Color", Color) = (0.024, 0.020, 0.018, 1)
        _AshColor("Scorched Rim Color", Color) = (0.095, 0.062, 0.042, 1)
        [HDR] _EmberColor("Ember Core Color", Color) = (3.6, 0.34, 0.03, 1)
        [HDR] _EmberHotColor("Ember Hot Yellow", Color) = (5.0, 1.15, 0.10, 1)
        _CrackScale("Char Crack Scale", Float) = 15.0
        _BurnCount("Active Burn Stamp Count", Float) = 0
        _AlphaFade("Fade Multiplier", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+8"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back
            Offset -16, -16

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _CharColor;
                half4 _AshColor;
                half4 _EmberColor;
                half4 _EmberHotColor;
                float _Heat;
                float _CrackScale;
                float _BurnCount;
                float _AlphaFade;
                // Stamps stored in OBJECT SPACE of the mesh (xyz = local point, w = local radius)!
                float4 _BurnPoints0;
                float4 _BurnPoints1;
                float4 _BurnPoints2;
                float4 _BurnPoints3;
                float4 _BurnPoints4;
                float4 _BurnPoints5;
                float4 _BurnPoints6;
                float4 _BurnPoints7;
                float4 _BurnPoints8;
                float4 _BurnPoints9;
                float4 _BurnPoints10;
                float4 _BurnPoints11;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posOS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            float Hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float3 Hash33(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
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

            // 100% STATIC object-space 3D Voronoi charcoal plates — locked permanently to the bark!
            float VoronoiEdge(float3 p, out float cellTone)
            {
                float3 n = floor(p);
                float3 f = frac(p);
                float d1 = 8.0;
                float d2 = 8.0;
                float tone = 0.5;
                for (int k = -1; k <= 1; k++)
                for (int j = -1; j <= 1; j++)
                for (int i = -1; i <= 1; i++)
                {
                    float3 g = float3(i, j, k);
                    float3 o = Hash33(n + g);
                    float3 r = g + o - f;
                    float d = dot(r, r);
                    if (d < d1)
                    {
                        d2 = d1;
                        d1 = d;
                        tone = o.x;
                    }
                    else if (d < d2)
                    {
                        d2 = d;
                    }
                }
                cellTone = tone;
                return sqrt(d2) - sqrt(d1);
            }

            float EvaluateStamp(float3 posOS, float4 stamp, float jagged)
            {
                if (stamp.w <= 0.0005) return 0.0;
                float d = distance(posOS, stamp.xyz);
                float r = stamp.w * (0.76 + 0.44 * jagged);
                return saturate(1.0 - d / max(r, 0.0005));
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                // Push cleanly in WORLD space (0.016m) so bark triangles can NEVER poke through or z-fight on any LOD/scale!
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float3 safeN = dot(normalWS, normalWS) > 0.0001 ? normalize(normalWS) : float3(0, 1, 0);
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz) + safeN * 0.016;
                output.posOS = input.positionOS.xyz;
                output.normalWS = safeN;
                output.positionCS = TransformWorldToHClip(posWS);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                int count = (int)_BurnCount;
                if (count <= 0 || _AlphaFade <= 0.005) discard;

                // Fixed world-equivalent static bark coordinates (does NOT shift when camera/tree moves!)
                float3 p = input.posOS;
                float jag = Noise3D(p * 11.0) * 0.65 + Noise3D(p * 24.0) * 0.35;

                float burn = 0.0;
                burn = max(burn, EvaluateStamp(p, _BurnPoints0, jag));
                if (count > 1) burn = max(burn, EvaluateStamp(p, _BurnPoints1, jag));
                if (count > 2) burn = max(burn, EvaluateStamp(p, _BurnPoints2, jag));
                if (count > 3) burn = max(burn, EvaluateStamp(p, _BurnPoints3, jag));
                if (count > 4) burn = max(burn, EvaluateStamp(p, _BurnPoints4, jag));
                if (count > 5) burn = max(burn, EvaluateStamp(p, _BurnPoints5, jag));
                if (count > 6) burn = max(burn, EvaluateStamp(p, _BurnPoints6, jag));
                if (count > 7) burn = max(burn, EvaluateStamp(p, _BurnPoints7, jag));
                if (count > 8) burn = max(burn, EvaluateStamp(p, _BurnPoints8, jag));
                if (count > 9) burn = max(burn, EvaluateStamp(p, _BurnPoints9, jag));
                if (count > 10) burn = max(burn, EvaluateStamp(p, _BurnPoints10, jag));
                if (count > 11) burn = max(burn, EvaluateStamp(p, _BurnPoints11, jag));

                if (burn <= 0.04) discard;

                // Warp coordinates slightly + stretch vertically so cracks read as fractured charred bark blocks (NOT round honeycomb!)
                float3 warp = float3(
                    Noise3D(p * 7.5 + float3(1.2, 4.1, 2.7)),
                    Noise3D(p * 7.5 + float3(5.3, 1.8, 6.2)),
                    Noise3D(p * 7.5 + float3(9.1, 3.4, 0.9))) - 0.5;
                float3 crackCoord = (p + warp * 0.045) * float3(_CrackScale, _CrackScale * 0.72, _CrackScale);
                float cellTone;
                float edge = VoronoiEdge(crackCoord, cellTone);
                float microNoise = Noise3D(p * 44.0);

                // Solid, crisp, STATIC dark matte charcoal scar fading cleanly from scorched brown-ash rim -> black charred wood
                float charMask = smoothstep(0.06, 0.28, burn);
                float deepChar = smoothstep(0.18, 0.55, burn);
                half3 baseBark = lerp(_AshColor.rgb, _CharColor.rgb * (0.62 + 0.70 * cellTone), deepChar);
                baseBark *= (0.76 + 0.36 * microNoise);

                // Thin, jagged glowing red-orange fissures ONLY inside deep charcoal center (matches reference burn photo!)
                float crackNoise = Noise3D(p * 26.0);
                float crackGlow = 1.0 - smoothstep(0.008, 0.092, edge);
                float crackCore = 1.0 - smoothstep(0.0, 0.036, edge);
                float innerPool = smoothstep(0.32, 0.78, burn) * (0.45 + 0.55 * crackNoise);
                float heat = saturate(_Heat);
                float pulse = 0.92 + 0.08 * sin(_Time.y * 4.5 + p.y * 6.0);
                float hotMask = crackGlow * innerPool * heat * pulse;
                float yellowHot = crackCore * innerPool * heat * pulse;

                // Fade smoothly in lockstep with the tree (never lingers after tree disappears!)
                float fade = saturate(_AlphaFade);
                half3 emberCol = lerp(_EmberColor.rgb, _EmberHotColor.rgb, saturate(yellowHot));
                half3 finalRgb = baseBark + emberCol * hotMask * 1.15 * fade;

                // Subtle static hot coal pinpricks inside deepest center
                float flecks = step(0.94, microNoise) * smoothstep(0.42, 0.78, burn) * heat * pulse;
                finalRgb += _EmberHotColor.rgb * flecks * 0.65 * fade;

                // Fully opaque across charcoal body until tree fades, so underlying brown bark NEVER bleeds through!
                float alpha = saturate(charMask) * fade;
                return half4(finalRgb, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
