Shader "VELO/URP/PbrRoad"
{
    Properties
    {
        _BaseMap ("Road Albedo", 2D) = "gray" {}
        _BumpMap ("Road Normal Map", 2D) = "bump" {}
        _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _BumpScale ("Normal Scale", Range(0.0, 2.0)) = 0.85
        _Smoothness ("Dry Smoothness", Range(0.0, 0.9)) = 0.24
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);

            // Global dynamic weather float set by DynamicWeatherAndSkyController (0 = dry, 1 = AlpineRain)
            float _VeloRoadWetness;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4  _BaseColor;
                half   _BumpScale;
                half   _Smoothness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
                half   fogFactor  : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.5);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(Hash21(i), Hash21(i + float2(1, 0)), u.x),
                    lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), u.x),
                    u.y);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = normalize(normInputs.normalWS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                float3 pWS = IN.positionWS;
                float3 nWS = normalize(IN.normalWS);

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb * _BaseColor.rgb;

                // Subtle macro tarmac patina + realistic dual wheel-track wear lanes
                float patina = ValueNoise(pWS.xz * 0.14) * 0.65 + ValueNoise(pWS.xz * 0.65) * 0.35;
                float microGrain = ValueNoise(pWS.xz * 9.5);
                albedo *= (half)lerp(0.88, 1.10, patina) * (half)lerp(0.93, 1.06, microGrain);

                // Wheel-track polish along left/right tire corridors (u ~ 0.28 and 0.72)
                float uFrac = frac(IN.uv.x);
                float trackL = exp(-pow((uFrac - 0.28) * 9.0, 2.0));
                float trackR = exp(-pow((uFrac - 0.72) * 9.0, 2.0));
                float tireTrack = saturate(trackL + trackR);
                albedo *= (half)lerp(1.0, 0.90, tireTrack * 0.45);

                // Dynamic Rain Puddles & Wet Tarmac Reflections
                float wetness = saturate(_VeloRoadWetness);
                float puddleNoise = ValueNoise(pWS.xz * 0.22 + float2(3.1, -1.7)) * 0.65
                                  + ValueNoise(pWS.xz * 0.75) * 0.35;
                float puddleMask = smoothstep(0.46, 0.68, puddleNoise) * wetness;
                albedo *= (half)lerp(1.0, 0.56, wetness * 0.65 + puddleMask * 0.35);

                // Analytical asphalt grain micro-normal (flattened to mirror-smooth inside rain puddles!)
                float bumpH = microGrain * 0.6 + patina * 0.4;
                float3 dPdx = ddx(pWS);
                float3 dPdy = ddy(pWS);
                float3 r1 = cross(dPdy, nWS);
                float3 r2 = cross(nWS, dPdx);
                float det = dot(dPdx, r1);
                float3 surfGrad = (abs(det) > 1e-6) ? (r1 * ddx(bumpH) + r2 * ddy(bumpH)) * (sign(det) / max(abs(det), 1e-4)) : float3(0, 0, 0);
                float grainStrength = (float)_BumpScale * 0.45 * (1.0 - puddleMask * 0.92);
                float3 bumpedN = normalize(nWS - clamp(surfGrad, -1.2, 1.2) * grainStrength);

                float4 shadowCoord = TransformWorldToShadowCoord(pWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 viewDir = normalize(GetWorldSpaceViewDir(pWS));

                half ndotl = saturate(dot(bumpedN, mainLight.direction));
                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation);
                half3 ambient = SampleSH(bumpedN) * 0.85h;

                // Additional local lights (bike headlight at night/rain!)
                #ifdef _ADDITIONAL_LIGHTS
                uint addCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < addCount; li++)
                {
                    Light addLight = GetAdditionalLight(li, pWS);
                    half addNdotL = saturate(dot(bumpedN, addLight.direction));
                    diffuse += addLight.color * (addNdotL * addLight.distanceAttenuation * addLight.shadowAttenuation);
                }
                #endif

                half3 litColor = albedo * (diffuse + ambient);

                // Specular & wet sky reflection (shimmering mirror sheen in rain puddles!)
                half effSmooth = saturate(_Smoothness + (half)(tireTrack * 0.12 + wetness * 0.38 + puddleMask * 0.36));
                half specPow = lerp(24.0h, 140.0h, effSmooth);
                half3 halfDir = normalize(mainLight.direction + viewDir);
                half spec = pow(saturate(dot(bumpedN, halfDir)), specPow) * (0.20h + effSmooth * 0.85h);
                litColor += mainLight.color * spec * mainLight.shadowAttenuation;

                if (wetness > 0.02)
                {
                    half fresnel = pow(1.0h - saturate(dot(bumpedN, viewDir)), 4.0h);
                    half3 skyRefl = lerp(half3(0.32h, 0.38h, 0.46h), half3(0.72h, 0.78h, 0.86h), fresnel);
                    litColor = lerp(litColor, skyRefl, (half)(fresnel * (0.22 * wetness + 0.55 * puddleMask)));
                }

                litColor = MixFog(litColor, IN.fogFactor);
                return half4(litColor, 1.0h);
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
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings ShadowPassVertex(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, _LightDirection));
                return OUT;
            }
            half4 ShadowPassFragment(Varyings IN) : SV_Target { return 0; }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
