Shader "VELO/URP/ArchitecturalRoof"
{
    Properties
    {
        _RoofTex ("Roof Tiles / Slate Albedo", 2D) = "white" {}
        _TexScale ("Roof Tile Metric Scale", Float) = 0.38
        _Smoothness ("Roof Smoothness", Range(0.0, 0.6)) = 0.24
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

            TEXTURE2D(_RoofTex); SAMPLER(sampler_RoofTex);

            CBUFFER_START(UnityPerMaterial)
                float _TexScale;
                half  _Smoothness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv0        : TEXCOORD0;
                half4  color      : COLOR; // rgb = roof tile/slate tint, a = style (<0.5 pitched tiles, >=0.5 flat urban)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float2 uv          : TEXCOORD2;
                half   fogFactor   : TEXCOORD3;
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
                OUT.uv = IN.uv0;
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                OUT.vertexColor = IN.color;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);

                float3 pWS = IN.positionWS;
                float3 nWS = normalize(IN.normalWS);
                bool isFlatUrban = IN.vertexColor.a >= 0.5h;

                half3 rawTex = SAMPLE_TEXTURE2D(_RoofTex, sampler_RoofTex, IN.uv * _TexScale).rgb;
                half texLum = dot(rawTex, half3(0.299h, 0.587h, 0.114h));
                half tileShade = lerp(0.76h, 1.24h, saturate(texLum * 1.35h));

                // Procedural tile row overlap ridges on pitched roofs
                if (!isFlatUrban)
                {
                    half rowRidge = 0.90h + 0.12h * (half)sin(IN.uv.y * 16.0);
                    half colSeam  = 0.94h + 0.08h * (half)sin(IN.uv.x * 24.0);
                    tileShade *= rowRidge * colSeam;
                }

                half3 albedo = IN.vertexColor.rgb * tileShade;

                float4 shadowCoord = TransformWorldToShadowCoord(pWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndotl = saturate(dot(nWS, mainLight.direction));
                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation * 1.08h);
                half3 ambient = SampleSH(nWS) * (0.76h + 0.18h * saturate(nWS.y));
                half3 litColor = albedo * (diffuse + ambient);

                half3 viewDir = normalize(GetWorldSpaceViewDir(pWS));
                half3 halfDir = normalize(mainLight.direction + viewDir);
                half spec = pow(saturate(dot(nWS, halfDir)), 36.0h) * _Smoothness * 0.25h;
                litColor += mainLight.color * spec * mainLight.shadowAttenuation;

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
