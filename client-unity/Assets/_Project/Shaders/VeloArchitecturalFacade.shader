Shader "VELO/URP/ArchitecturalFacade"
{
    Properties
    {
        _WallTex ("Wall Plaster / Masonry Albedo", 2D) = "white" {}
        _StoneTex ("Plinth Stone Albedo", 2D) = "gray" {}
        _TexScale ("Wall Texture Metric Scale", Float) = 0.28
        _GlassReflectivity ("Window Glass Specular", Range(0.2, 1.5)) = 0.95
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

            TEXTURE2D(_WallTex);  SAMPLER(sampler_WallTex);
            TEXTURE2D(_StoneTex); SAMPLER(sampler_StoneTex);

            float _VeloNightGlow;

            CBUFFER_START(UnityPerMaterial)
                float _TexScale;
                half  _GlassReflectivity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv0        : TEXCOORD0; // x = meters along wall, y = meters above ground
                float2 uv1        : TEXCOORD1; // x = total wall height (m), y = per-building seed [0..1]
                half4  color      : COLOR;     // rgb = facade tint, a = (category + 0.5) / 8.0
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float2 uvMetric    : TEXCOORD2;
                float2 meta        : TEXCOORD3;
                half   fogFactor   : TEXCOORD4;
                half4  vertexColor : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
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
                OUT.uvMetric = IN.uv0;
                OUT.meta = IN.uv1;
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                OUT.vertexColor = IN.color;
                return OUT;
            }

            half3 PickShutterColor(float seed)
            {
                if (seed < 0.22) return half3(0.24h, 0.36h, 0.30h); // Sage green
                if (seed < 0.44) return half3(0.25h, 0.36h, 0.48h); // Provence blue-grey
                if (seed < 0.66) return half3(0.36h, 0.24h, 0.16h); // Warm oak wood
                if (seed < 0.84) return half3(0.28h, 0.30h, 0.34h); // Anthracite slate
                return half3(0.56h, 0.54h, 0.49h);                  // Classic cream-grey
            }

            half3 PickAwningColor(float seed)
            {
                if (seed < 0.25) return half3(0.56h, 0.14h, 0.16h); // Parisian bistro burgundy
                if (seed < 0.50) return half3(0.14h, 0.34h, 0.24h); // Classic brasserie green
                if (seed < 0.75) return half3(0.16h, 0.26h, 0.44h); // Deep navy boutique
                return half3(0.22h, 0.23h, 0.26h);                  // Sleek anthracite
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);

                float3 pWS = IN.positionWS;
                float3 nWS = normalize(IN.normalWS);
                float wallX = IN.uvMetric.x;
                float wallY = IN.uvMetric.y;
                float wallH = max(3.0, IN.meta.x);
                float seed  = IN.meta.y;

                // Decode OsmBuildingCategory (0=House, 1=Apartment, 2=Commercial, 3=Industrial, 4=Church, 5=Civic, 6=Farm, 7=Garage)
                int cat = (int)clamp(floor(IN.vertexColor.a * 8.0), 0.0, 7.0);

                // 1. Textured plaster / stone / corrugated panel base modulated by per-building tint
                half3 rawTex = SAMPLE_TEXTURE2D(_WallTex, sampler_WallTex, IN.uvMetric * _TexScale).rgb;
                half texDetail = lerp(0.84h, 1.16h, saturate(dot(rawTex, half3(0.33h, 0.34h, 0.33h)) * 1.18h));
                half3 wallAlbedo = IN.vertexColor.rgb * texDetail;

                // Category-specific wall material grain
                if (cat == 3) // Industrial: vertical corrugated metal cladding ribs
                {
                    half rib = 0.90h + 0.12h * (half)sin(wallX * 18.0);
                    wallAlbedo *= rib;
                }
                else if (cat == 4 || cat == 6) // Church & Farm: cut ashlar / rustic stone masonry courses
                {
                    half3 stoneGrain = SAMPLE_TEXTURE2D(_StoneTex, sampler_StoneTex, IN.uvMetric * 0.45).rgb;
                    half courseLine = 1.0h - 0.10h * (half)step(0.92, frac(wallY * 2.2));
                    wallAlbedo = lerp(wallAlbedo, wallAlbedo * (0.76h + 0.48h * stoneGrain.g), 0.55h) * courseLine;
                }

                // 2. Ground stone plinth / foundation (y < 0.88 m) with molding
                half3 stoneTex = SAMPLE_TEXTURE2D(_StoneTex, sampler_StoneTex, IN.uvMetric * 0.42).rgb;
                half3 plinthCol = lerp(half3(0.34h, 0.33h, 0.31h), half3(0.52h, 0.49h, 0.44h), stoneTex.g) * lerp(0.85h, 1.15h, stoneTex.r);
                float plinthH = (cat == 3) ? 1.15 : 0.84;
                float plinthMask = 1.0 - smoothstep(plinthH - 0.06, plinthH + 0.02, wallY);
                float plinthTrim = smoothstep(plinthH - 0.02, plinthH + 0.02, wallY) * (1.0 - smoothstep(plinthH + 0.06, plinthH + 0.11, wallY));
                wallAlbedo = lerp(wallAlbedo, plinthCol, (half)plinthMask);
                wallAlbedo = lerp(wallAlbedo, wallAlbedo * 1.12h + half3(0.05h, 0.05h, 0.04h), (half)(plinthTrim * 0.65));

                // 3. Cornice molding & roof-overhang Ambient Occlusion
                float distFromTop = wallH - wallY;
                float corniceBand = smoothstep(0.0, 0.06, distFromTop) * (1.0 - smoothstep(0.18, 0.24, distFromTop));
                wallAlbedo = lerp(wallAlbedo, half3(0.84h, 0.82h, 0.78h) * texDetail, (half)(corniceBand * 0.55));

                half eaveAo = (half)lerp(0.60, 1.0, smoothstep(0.05, 0.72, distFromTop));
                half groundAo = (half)lerp(0.66, 1.0, smoothstep(0.0, 0.60, wallY));

                // 4. Category-Specific Architectural Openings
                half3 surfaceAlbedo = wallAlbedo;
                half smoothness = (cat == 3) ? 0.34h : 0.14h;
                half glassMask = 0.0h;
                half warmGlow = 0.0h;

                if (cat == 7) // GARAGE / SHED: wide slatted garage door only, zero multi-story windows
                {
                    float gBay = frac(wallX / 4.2);
                    float gIdx = floor(wallX / 4.2);
                    if (fmod(gIdx, 2.0) < 0.5 && abs(gBay - 0.5) < 0.34 && wallY > 0.05 && wallY < min(2.25, wallH - 0.45))
                    {
                        half slats = 0.86h + 0.16h * (half)sin(wallY * 42.0);
                        surfaceAlbedo = half3(0.56h, 0.58h, 0.60h) * slats;
                        smoothness = 0.38h;
                    }
                }
                else if (cat == 3) // INDUSTRIAL / WAREHOUSE: loading roller door + upper clerestory strip windows
                {
                    float bayW = 5.2;
                    float fx = frac(wallX / bayW);
                    float bIdx = floor(wallX / bayW);
                    if (wallY > 0.05 && wallY < 3.4 && fmod(bIdx, 2.0) < 0.5 && abs(fx - 0.5) < 0.30)
                    {
                        // Industrial roller shutter loading bay
                        half slats = 0.82h + 0.18h * (half)sin(wallY * 36.0);
                        surfaceAlbedo = half3(0.32h, 0.35h, 0.39h) * slats;
                        smoothness = 0.42h;
                    }
                    else if (distFromTop > 0.55 && distFromTop < 1.85 && wallY > 3.6 && abs(fx - 0.5) < 0.42)
                    {
                        // High clerestory industrial glass ribbon
                        bool frame = abs(fx - 0.5) > 0.39 || distFromTop < 0.65 || distFromTop > 1.75 || abs(frac(fx * 4.0) - 0.5) > 0.46;
                        if (frame) { surfaceAlbedo = half3(0.22h, 0.24h, 0.28h); smoothness = 0.45h; }
                        else { glassMask = 1.0h; warmGlow = 0.10h; }
                    }
                }
                else if (cat == 4) // CHURCH / MONUMENT: tall arched gothic lancet windows + grand portal
                {
                    float bayW = 3.8;
                    float fx = frac(wallX / bayW);
                    float bIdx = floor(wallX / bayW);
                    float dx = abs(fx - 0.5);
                    if (fmod(bIdx, 3.0) < 0.5 && wallY > 0.05 && wallY < 3.8 && dx < 0.28)
                    {
                        // Grand arched wooden church portal
                        float arch = (wallY > 2.6) ? sqrt(max(0.0, 1.0 - pow((wallY - 2.6) / 1.2, 2.0))) * 0.26 : 0.26;
                        if (dx < arch)
                        {
                            surfaceAlbedo = half3(0.26h, 0.17h, 0.11h) * (0.90h + 0.12h * (half)sin(fx * 80.0));
                            smoothness = 0.28h;
                        }
                    }
                    else if (wallY > 3.2 && distFromTop > 1.4 && dx < 0.20)
                    {
                        // Tall arched gothic stained-glass lancet window
                        float wTop = wallH - 1.5;
                        float archStart = max(5.0, wTop - 1.4);
                        float archW = (wallY > archStart) ? sqrt(max(0.0, 1.0 - pow((wallY - archStart) / max(0.5, wTop - archStart), 2.0))) * 0.18 : 0.18;
                        if (dx < archW)
                        {
                            bool stoneTracery = (dx > archW - 0.025) || (dx < 0.012);
                            if (stoneTracery) { surfaceAlbedo = half3(0.76h, 0.73h, 0.67h); }
                            else { glassMask = 1.0h; warmGlow = 0.24h; }
                        }
                    }
                }
                else if (cat == 6) // FARM / BARN: rustic wide wooden barn doors + small loft windows
                {
                    float bayW = 4.4;
                    float fx = frac(wallX / bayW);
                    float bIdx = floor(wallX / bayW);
                    float dx = abs(fx - 0.5);
                    if (fmod(bIdx, 2.0) < 0.5 && wallY > 0.05 && wallY < min(2.9, wallH - 0.8) && dx < 0.34)
                    {
                        // Rustic timber barn door
                        half plank = 0.86h + 0.18h * (half)sin(fx * 64.0);
                        surfaceAlbedo = half3(0.36h, 0.23h, 0.13h) * plank;
                        smoothness = 0.18h;
                    }
                    else if (wallY > 3.2 && distFromTop > 0.6 && wallY < wallH - 0.6 && dx < 0.13 && frac(wallY / 3.0) > 0.25 && frac(wallY / 3.0) < 0.72)
                    {
                        // Small hayloft window
                        bool frame = dx > 0.105;
                        if (frame) surfaceAlbedo = half3(0.32h, 0.22h, 0.14h);
                        else { glassMask = 1.0h; warmGlow = 0.04h; }
                    }
                }
                else
                {
                    // HOUSE (0), APARTMENT (1), COMMERCIAL (2), CIVIC (5)
                    bool isUrbanStyle = (cat == 1 || cat == 2 || cat == 5);
                    float floorH = (cat == 5) ? 3.55 : (isUrbanStyle ? 3.20 : 2.95);
                    float bayW   = (cat == 5) ? 2.80 : (isUrbanStyle ? 2.40 : 2.65);

                    float floorIdx = floor(max(0.0, wallY) / floorH);
                    float fy = frac(max(0.0, wallY) / floorH);
                    float bayIdx = floor(wallX / bayW);
                    float fx = frac(wallX / bayW);

                    if (isUrbanStyle && floorIdx >= 1.0 && fy < 0.06)
                    {
                        wallAlbedo *= 0.86h;
                        surfaceAlbedo = wallAlbedo;
                    }

                    // Civic vertical limestone pilasters between bays
                    if (cat == 5 && (fx < 0.07 || fx > 0.93) && wallY > 0.85)
                    {
                        surfaceAlbedo = wallAlbedo * 1.08h + half3(0.03h, 0.03h, 0.02h);
                    }

                    float floorTopY = (floorIdx + 1.0) * floorH;
                    bool validFloor = (wallY > 0.02) && (floorTopY <= wallH + 0.25) && (distFromTop > 0.34);

                    if (validFloor)
                    {
                        float cellRand = Hash21(float2(bayIdx + seed * 37.0, floorIdx + seed * 19.0));
                        bool isGroundFloor = floorIdx < 0.5;

                        if (isGroundFloor && cat == 2 && wallY > 0.10 && wallY < 3.05)
                        {
                            // COMMERCIAL SHOPFRONT: colorful fascia/awning band + bright wide storefront glass
                            float dx = abs(fx - 0.5);
                            if (wallY >= 2.52 && wallY <= 3.02)
                            {
                                surfaceAlbedo = PickAwningColor(seed);
                                smoothness = 0.35h;
                            }
                            else if (dx < 0.43 && wallY < 2.52)
                            {
                                surfaceAlbedo = half3(0.18h, 0.19h, 0.22h);
                                smoothness = 0.48h;
                                if (dx < 0.39 && wallY > 0.26 && wallY < 2.40)
                                {
                                    glassMask = 1.0h;
                                    warmGlow = 0.42h; // Welcoming lit shopfront interior!
                                }
                            }
                        }
                        else if (isGroundFloor && cat == 0 && (fmod(bayIdx, 4.0) < 0.5) && wallY < 2.35)
                        {
                            // HOUSE FRONT DOOR
                            float dx = abs(fx - 0.5);
                            if (dx < 0.24 && wallY < 2.22)
                            {
                                surfaceAlbedo = half3(0.76h, 0.74h, 0.69h);
                                if (dx < 0.19 && wallY < 2.12 && wallY > 0.06)
                                {
                                    half plank = 0.92h + 0.12h * (half)sin(fx * 95.0);
                                    surfaceAlbedo = lerp(half3(0.32h, 0.20h, 0.12h), half3(0.22h, 0.28h, 0.32h), (half)step(0.6, seed)) * plank;
                                    smoothness = 0.35h;
                                    if (dx < 0.12 && wallY > 1.42 && wallY < 1.92) glassMask = 1.0h;
                                }
                            }
                        }
                        else if (isGroundFloor && cat == 1 && wallY > 0.12 && wallY < 2.65)
                        {
                            // APARTMENT LOBBY / GROUND BAY
                            float dx = abs(fx - 0.5);
                            if (dx < 0.39)
                            {
                                surfaceAlbedo = half3(0.20h, 0.22h, 0.25h);
                                smoothness = 0.45h;
                                if (dx < 0.35 && wallY > 0.28 && wallY < 2.50)
                                {
                                    glassMask = 1.0h;
                                    warmGlow = (cellRand > 0.45) ? 0.22h : 0.05h;
                                }
                            }
                        }
                        else
                        {
                            // STANDARD ARCHITECTURAL WINDOWS
                            float winHalfW = (cat == 5) ? 0.28 : (isUrbanStyle ? 0.26 : 0.20);
                            float winYMin  = isUrbanStyle ? 0.24 : 0.34;
                            float winYMax  = isUrbanStyle ? 0.84 : 0.80;
                            float dx = abs(fx - 0.5);
                            bool hasWindow = isUrbanStyle || (cellRand > 0.14);

                            if (hasWindow)
                            {
                                // Windowsill + drop shadow
                                if (dx < winHalfW + 0.045 && fy >= winYMin - 0.055 && fy < winYMin)
                                {
                                    float isShadow = step(fy, winYMin - 0.025);
                                    surfaceAlbedo = lerp(half3(0.78h, 0.76h, 0.72h), wallAlbedo * 0.65h, (half)isShadow);
                                }

                                // Rural House Wooden Shutters
                                if (cat == 0 && dx >= winHalfW + 0.015 && dx < winHalfW + 0.165 && fy >= winYMin && fy <= winYMax)
                                {
                                    half3 shutCol = PickShutterColor(seed);
                                    half louver = 0.86h + 0.16h * (half)sin(fy * 120.0);
                                    surfaceAlbedo = shutCol * louver;
                                    smoothness = 0.24h;
                                }

                                // Frame, mullions, glass & French balcony railings
                                if (dx <= winHalfW && fy >= winYMin && fy <= winYMax)
                                {
                                    bool isOuterFrame = (dx > winHalfW - 0.026) || (fy < winYMin + 0.032) || (fy > winYMax - 0.032);
                                    bool isMullion = (dx < 0.012) || (abs(fy - (winYMin + (winYMax - winYMin) * 0.56)) < 0.014);

                                    if (isOuterFrame || isMullion)
                                    {
                                        surfaceAlbedo = (cat == 1 || cat == 2) ? half3(0.24h, 0.26h, 0.30h) : half3(0.90h, 0.89h, 0.86h);
                                        smoothness = 0.32h;
                                    }
                                    else
                                    {
                                        glassMask = 1.0h;
                                        if (cellRand > 0.72) warmGlow = 0.28h;
                                        else if (cellRand > 0.52) warmGlow = 0.08h;

                                        if ((cat == 1 || cat == 2) && fy < winYMin + 0.18)
                                        {
                                            float railBar = step(0.86, frac(fx * 18.0)) + step(winYMin + 0.16, fy);
                                            if (railBar > 0.5)
                                            {
                                                glassMask = 0.0h;
                                                surfaceAlbedo = half3(0.14h, 0.15h, 0.17h);
                                                smoothness = 0.55h;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // 5. Reflective Window Glass Shading
                float4 shadowCoord = TransformWorldToShadowCoord(pWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 viewDir = normalize(GetWorldSpaceViewDir(pWS));

                if (glassMask > 0.5h)
                {
                    half fresnel = pow(1.0h - saturate(dot(nWS, viewDir)), 3.0h);
                    half3 interiorCol = lerp(half3(0.06h, 0.09h, 0.13h), half3(0.32h, 0.26h, 0.18h), warmGlow);
                    half3 skyReflect = lerp(half3(0.30h, 0.44h, 0.62h), half3(0.72h, 0.84h, 0.96h), saturate(fresnel * 1.4h + 0.25h));
                    half3 glassBase = lerp(interiorCol, skyReflect, saturate(0.28h + fresnel * 0.65h));
                    half3 halfDir = normalize(mainLight.direction + viewDir);
                    half spec = pow(saturate(dot(nWS, halfDir)), 96.0h) * _GlassReflectivity;
                    half nightBoost = (half)saturate(_VeloNightGlow);
                    half3 litGlass = glassBase + mainLight.color * spec * mainLight.shadowAttenuation * 0.85h;
                    // Warm glowing Parisian apartments & illuminated shopfronts at Golden Sunset & Night (triggers subtle HDR Bloom!)
                    half shopBoost = (wallY < 3.6 && (cat == 1 || cat == 2)) ? 1.35h : 1.0h;
                    litGlass += half3(1.05h, 0.80h, 0.46h) * warmGlow * (0.35h + nightBoost * 1.65h) * shopBoost;

                    float camDistG = distance(_WorldSpaceCameraPos, pWS);
                    half aerialG = (half)saturate((camDistG - 420.0) / 1700.0) * 0.36h;
                    litGlass = lerp(litGlass, half3(0.58h, 0.74h, 0.90h), aerialG);
                    litGlass = MixFog(litGlass, IN.fogFactor);
                    return half4(litGlass, 1.0h);
                }

                // 6. Standard URP Diffuse + Ambient + AO Lighting
                half ndotl = saturate(dot(nWS, mainLight.direction));
                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation * 1.05h);
                half3 ambient = SampleSH(nWS) * 0.82h;
                half3 litColor = surfaceAlbedo * (diffuse + ambient) * (eaveAo * groundAo);

                half3 halfDirW = normalize(mainLight.direction + viewDir);
                half specW = pow(saturate(dot(nWS, halfDirW)), 28.0h) * smoothness * 0.22h;
                litColor += mainLight.color * specW * mainLight.shadowAttenuation;

                float camDist = distance(_WorldSpaceCameraPos, pWS);
                half aerial = (half)saturate((camDist - 420.0) / 1700.0) * 0.36h;
                litColor = lerp(litColor, half3(0.58h, 0.74h, 0.90h), aerial);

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
