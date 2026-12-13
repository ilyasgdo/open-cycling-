Shader "VELO/URP/TriplanarTerrain"
{
    Properties
    {
        _GrassTex ("Grass Albedo", 2D) = "white" {}
        _RockTex ("Rock Albedo", 2D) = "white" {}
        _SnowTex ("Snow Albedo", 2D) = "white" {}
        _SatelliteTex ("Global Satellite Imagery", 2D) = "white" {}
        _SatBounds ("Satellite ENU Bounds (minX, minZ, invSpanX, invSpanZ)", Vector) = (0, 0, 0.00025, 0.00025)
        _UseSatellite ("Use Satellite Draping (0/1)", Float) = 0.0
        _GrassColor ("Grass Tint", Color) = (0.58, 0.72, 0.36, 1)
        _ForestColor ("Forest Tint", Color) = (0.30, 0.44, 0.22, 1)
        _MeadowWarmColor ("Warm Meadow Tint", Color) = (0.72, 0.66, 0.38, 1)
        _RockColor ("Rock Tint", Color) = (0.64, 0.65, 0.68, 1)
        _SnowColor ("Snow Tint", Color) = (0.96, 0.98, 1.0, 1)
        _TileScale ("World Tile Scale", Float) = 0.14
        _RockSlopeStart ("Rock Slope Start (1-normal.y)", Range(0.05, 0.6)) = 0.10
        _RockSlopeEnd ("Rock Slope End (1-normal.y)", Range(0.1, 0.8)) = 0.26
        _SnowStartHeight ("Snow Start Local Y (m)", Float) = 240.0
        _SnowBlendRange ("Snow Blend Range (m)", Float) = 120.0
        _Smoothness ("Surface Smoothness", Range(0.0, 0.6)) = 0.18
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
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_GrassTex);     SAMPLER(sampler_GrassTex);
            TEXTURE2D(_RockTex);      SAMPLER(sampler_RockTex);
            TEXTURE2D(_SnowTex);      SAMPLER(sampler_SnowTex);
            TEXTURE2D(_SatelliteTex); SAMPLER(sampler_SatelliteTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _SatBounds;
                float  _UseSatellite;
                half4 _GrassColor;
                half4 _ForestColor;
                half4 _MeadowWarmColor;
                half4 _RockColor;
                half4 _SnowColor;
                float _TileScale;
                float _RockSlopeStart;
                float _RockSlopeEnd;
                float _SnowStartHeight;
                float _SnowBlendRange;
                half _Smoothness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                half   fogFactor   : TEXCOORD2;
                half4  vertexColor : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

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
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                OUT.vertexColor = IN.color;
                return OUT;
            }

            // Fast GPU hash & 2D value noise for crisp procedural micro-detail & anti-tiling
            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise2D(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float Fbm2(float2 p)
            {
                float v = ValueNoise2D(p) * 0.65;
                v += ValueNoise2D(p * 2.13 + float2(17.3, 9.1)) * 0.35;
                return v;
            }

            half3 SampleTriplanar(TEXTURE2D_PARAM(tex, samp), float3 posWS, float3 absNormal, float scale)
            {
                float3 weights = pow(max(absNormal, 0.001), 4.0);
                weights /= (weights.x + weights.y + weights.z);

                half3 xProj = SAMPLE_TEXTURE2D(tex, samp, posWS.zy * scale).rgb;
                half3 yProj = SAMPLE_TEXTURE2D(tex, samp, posWS.xz * scale).rgb;
                half3 zProj = SAMPLE_TEXTURE2D(tex, samp, posWS.xy * scale).rgb;
                return xProj * weights.x + yProj * weights.y + zProj * weights.z;
            }

            // Urban Parisian ashlar paving flagstones (returns height in x, per-stone tone variation in y)
            float2 EvaluateUrbanPaving(float2 xz)
            {
                float2 scaled = float2(xz.x * 1.15, xz.y * 1.85);
                float row = floor(scaled.y);
                scaled.x += fmod(abs(row), 2.0) * 0.5; // staggered brick/flagstone bond
                float2 cell = floor(scaled);
                float2 f = frac(scaled);

                // Crisp mortar joints between stones
                float edgeX = smoothstep(0.0, 0.055, f.x) * smoothstep(0.0, 0.055, 1.0 - f.x);
                float edgeY = smoothstep(0.0, 0.075, f.y) * smoothstep(0.0, 0.075, 1.0 - f.y);
                float bevel = edgeX * edgeY;
                float stoneRnd = Hash21(cell);
                float grain = ValueNoise2D(xz * 8.5) * 0.12;
                return float2(bevel * (0.85 + grain), stoneRnd);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);

                float3 nWS = normalize(IN.normalWS);
                float3 absN = abs(nWS);
                float3 pWS = IN.positionWS;
                float camDist = distance(_WorldSpaceCameraPos, pWS);
                float nearDetailFade = 1.0 - smoothstep(28.0, 140.0, camDist);

                // Multi-frequency organic landscape patchiness (eliminates repetitive tiling)
                float macroA = Fbm2(pWS.xz * 0.009 + float2(1.7, -2.3));
                float macroB = ValueNoise2D(pWS.xz * 0.032 + float2(-4.1, 6.2));
                float microGrass = Fbm2(pWS.xz * 1.65);
                float fineTuft = ValueNoise2D(pWS.xz * 5.2);

                // Dual-scale triplanar sampling (crisp high-res close-up + broad anti-tiling macro)
                float baseScale = max(_TileScale, 0.11);
                half3 grassNear = SampleTriplanar(TEXTURE2D_ARGS(_GrassTex, sampler_GrassTex), pWS, absN, baseScale * 1.35);
                half3 grassFar  = SampleTriplanar(TEXTURE2D_ARGS(_GrassTex, sampler_GrassTex), pWS, absN, baseScale * 0.28);
                half3 grassSample = lerp(grassNear, grassFar, (half)smoothstep(18.0, 110.0, camDist) * 0.55h + 0.18h);

                half3 rockNear  = SampleTriplanar(TEXTURE2D_ARGS(_RockTex, sampler_RockTex), pWS, absN, baseScale * 0.95);
                half3 rockFar   = SampleTriplanar(TEXTURE2D_ARGS(_RockTex, sampler_RockTex), pWS, absN, baseScale * 0.18);
                half3 rockSample = lerp(rockNear, rockFar, (half)smoothstep(25.0, 160.0, camDist) * 0.55h + 0.22h);

                half3 snowSample = SampleTriplanar(TEXTURE2D_ARGS(_SnowTex, sampler_SnowTex), pWS, absN, baseScale * 0.55);

                // Natural rich European meadow & woodland soil palette (no washed-out pastel mint)
                half3 meadowTint = lerp(_ForestColor.rgb, _GrassColor.rgb, (half)macroA);
                meadowTint = lerp(meadowTint, _MeadowWarmColor.rgb, (half)(macroB * 0.34));
                half3 soilTint = IN.vertexColor.rgb;
                half pavedMask = IN.vertexColor.a;

                // Crisp grass blade / clover micro-variation on organic ground
                half grassMicroMod = (half)lerp(0.82, 1.16, microGrass * 0.65 + fineTuft * 0.35);
                half3 grassLayer = grassSample * lerp(meadowTint, soilTint, 0.68h) * grassMicroMod;

                // Authentic Parisian warm-grey stone paving flagstones on urban ground (`pavedMask`)
                float2 paving = EvaluateUrbanPaving(pWS.xz);
                half pavingJoint = (half)lerp(0.68, 1.04, paving.x);
                half stoneVar = (half)lerp(0.90, 1.09, paving.y);
                half3 warmUrbanStone = half3(0.72h, 0.71h, 0.68h) * stoneVar * pavingJoint;
                half3 pavedLayer = rockSample * lerp(soilTint, warmUrbanStone, (half)(0.58 * nearDetailFade + 0.22));
                half3 groundBase = lerp(grassLayer, pavedLayer, pavedMask);

                // Stratified geological rock cliffs with horizontal sedimentary bands & dark fissures
                float strata = sin(pWS.y * 0.85 + Fbm2(pWS.xz * 0.04) * 5.0) * 0.5 + 0.5;
                half strataShade = (half)lerp(0.76, 1.14, strata);
                half3 rockLayer = rockSample * _RockColor.rgb * strataShade;
                half3 snowLayer = snowSample * _SnowColor.rgb;

                // Slope-driven granite cliffs (zero UV stretching via triplanar)
                float slope = 1.0 - saturate(nWS.y);
                half rockMask = (half)smoothstep(_RockSlopeStart, _RockSlopeEnd, slope);

                // Altitude-driven alpine snowcap on high ridges
                float snowAltFactor = saturate((pWS.y - _SnowStartHeight) / max(1.0, _SnowBlendRange));
                half snowMask = (half)(snowAltFactor * (1.0 - smoothstep(0.24, 0.48, slope)));

                half3 albedo = lerp(groundBase, rockLayer, rockMask);

                // Distance-adaptive satellite draping:
                // - Close up (< 40 m): keep crisp triplanar PBR & paving dominant (only ~34% satellite macro color harmony!)
                // - Mid/far (50-350 m+): blend up to 82% real aerial satellite imagery for authentic real-world landscape!
                if (_UseSatellite > 0.5)
                {
                    float2 satUV = (pWS.xz - _SatBounds.xy) * _SatBounds.zw;
                    float edgeX = smoothstep(0.0, 0.03, satUV.x) * (1.0 - smoothstep(0.97, 1.0, satUV.x));
                    float edgeZ = smoothstep(0.0, 0.03, satUV.y) * (1.0 - smoothstep(0.97, 1.0, satUV.y));
                    half inBounds = (half)(edgeX * edgeZ);

                    half3 satRaw = SAMPLE_TEXTURE2D(_SatelliteTex, sampler_SatelliteTex, saturate(satUV)).rgb;
                    half nearDetailLum = dot(grassNear, half3(0.299h, 0.587h, 0.114h));
                    half rockDetailLum = dot(rockNear, half3(0.299h, 0.587h, 0.114h));
                    half mineralBlend = max(rockMask, pavedMask);
                    half detailGain = lerp(
                        lerp(0.74h, 1.26h, saturate(nearDetailLum * 1.35h)) * grassMicroMod,
                        lerp(0.72h, 1.28h, saturate(rockDetailLum * 1.35h)) * pavingJoint,
                        mineralBlend);

                    half3 satDetailed = satRaw * detailGain;
                    half3 cliffBlended = lerp(satDetailed, rockLayer * lerp(half3(1, 1, 1), satRaw * 1.30h, 0.35h), rockMask * 0.80h);

                    // Suppress blurry close-up satellite smear near the bike (especially on urban paving!)
                    float distSatWeight = lerp(0.32, 0.82, smoothstep(24.0, 220.0, camDist));
                    distSatWeight *= lerp(1.0, 0.55, (float)pavedMask * nearDetailFade);
                    albedo = lerp(albedo, cliffBlended, inBounds * (half)distSatWeight);
                }

                albedo = lerp(albedo, snowLayer, snowMask);

                // Analytical procedural micro-normal perturbation (real sunlight bump relief on grass, paving & granite!)
                float bumpH = lerp(microGrass * 0.65 + fineTuft * 0.35, paving.x, (float)pavedMask);
                bumpH = lerp(bumpH, strata * 0.55 + Fbm2(pWS.xy * 0.6 + pWS.zy * 0.6) * 0.45, (float)rockMask);
                float texLum = dot(albedo, half3(0.299h, 0.587h, 0.114h));
                float combinedHeight = bumpH * 0.65 + texLum * 0.35;
                float dHx = ddx(combinedHeight);
                float dHy = ddy(combinedHeight);
                float bumpStrength = lerp(0.55, 1.35, max((float)rockMask, (float)pavedMask * 0.75)) * (0.28 + 0.72 * nearDetailFade);
                float3 dPdx = ddx(pWS);
                float3 dPdy = ddy(pWS);
                float3 r1 = cross(dPdy, nWS);
                float3 r2 = cross(nWS, dPdx);
                float det = dot(dPdx, r1);
                float3 surfGrad = (abs(det) > 1e-6) ? (r1 * dHx + r2 * dHy) * (sign(det) / max(abs(det), 1e-4)) : float3(0, 0, 0);
                float3 bumpedN = normalize(nWS - clamp(surfGrad, -1.5, 1.5) * bumpStrength);

                float4 shadowCoord = TransformWorldToShadowCoord(pWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndotl = saturate(dot(bumpedN, mainLight.direction));
                half geomNdotl = saturate(dot(nWS, mainLight.direction));
                half slopeRelief = lerp(0.74h, 1.16h, smoothstep(0.06h, 0.86h, geomNdotl));
                half halfLambert = ndotl * 0.62h + 0.38h;
                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation * 1.10h + halfLambert * 0.12h);

                // Crevice ambient occlusion (darkens grass roots, paving joints & rock fissures naturally)
                half creviceAo = (half)lerp(0.84, 1.05, saturate(bumpH));
                half3 ambient = SampleSH(bumpedN) * (0.68h + 0.22h * saturate(bumpedN.y)) * creviceAo;
                // Subtle cool sky shadow tint on alpine snow
                ambient = lerp(ambient, ambient * half3(0.82h, 0.90h, 1.08h), snowMask * 0.55h);

                half3 litColor = albedo * slopeRelief * (diffuse + ambient);

                // Physically plausible specular response (matte grass, subtle mineral sheen on wet rock/stone, sparkling snow)
                half3 viewDir = normalize(GetWorldSpaceViewDir(pWS));
                half3 halfDir = normalize(mainLight.direction + viewDir);
                half specPow = lerp(24.0h, 52.0h, max(snowMask, pavedMask));
                half specStrength = _Smoothness * 0.35h + pavedMask * 0.14h + rockMask * 0.12h + snowMask * 0.45h;
                half spec = pow(saturate(dot(bumpedN, halfDir)), specPow) * specStrength;
                litColor += mainLight.color * spec * mainLight.shadowAttenuation * 0.26h;

                // Subtle alpine aerial perspective blue haze on distant peaks (> 420 m)
                half aerial = (half)saturate((camDist - 420.0) / 1700.0) * 0.34h;
                half3 hazeCol = half3(0.58h, 0.74h, 0.90h);
                litColor = lerp(litColor, hazeCol, aerial);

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

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings ShadowPassVertex(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, _LightDirection));
                return OUT;
            }

            half4 ShadowPassFragment(Varyings IN) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
