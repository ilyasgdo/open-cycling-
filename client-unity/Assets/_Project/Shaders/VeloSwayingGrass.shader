Shader "VELO/URP/SwayingGrass"
{
    Properties
    {
        _BaseColor ("Grass Base", Color) = (0.36, 0.52, 0.22, 1)
        _TipColor ("Grass Sunlit Tip", Color) = (0.64, 0.78, 0.34, 1)
        _WindStrength ("Wind Sway Strength", Range(0.0, 0.4)) = 0.14
        _WindSpeed ("Wind Speed", Range(0.5, 5.0)) = 2.1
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
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _TipColor;
                float _WindStrength;
                float _WindSpeed;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0; // uv.y = 0 at ground root, 1 at blade tip
                half4  color      : COLOR;     // per-blade tint variation (grass / wildflowers!)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float  tipFactor   : TEXCOORD2;
                half   fogFactor   : TEXCOORD3;
                half4  vertexColor : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);

                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float tip = saturate(IN.uv.y);
                float windPhase = _Time.y * _WindSpeed + posWS.x * 0.45 + posWS.z * 0.38;
                float gust = sin(windPhase) * 0.65 + sin(windPhase * 2.3 + 1.1) * 0.35;
                posWS.x += gust * _WindStrength * tip * tip;
                posWS.z += cos(windPhase * 0.85) * _WindStrength * 0.6 * tip * tip;

                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.positionWS = posWS;
                OUT.normalWS = normalize(TransformObjectToWorldNormal(IN.normalOS));
                OUT.tipFactor = tip;
                OUT.fogFactor = ComputeFogFactor(OUT.positionCS.z);
                OUT.vertexColor = IN.color;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                float3 pWS = IN.positionWS;
                float3 nWS = normalize(lerp(IN.normalWS, float3(0, 1, 0), 0.55));
                half tip = (half)IN.tipFactor;

                half3 grassCol = lerp(_BaseColor.rgb, _TipColor.rgb, tip) * IN.vertexColor.rgb;
                // Root contact occlusion so grass tufts blend seamlessly into the soil!
                half rootAo = lerp(0.55h, 1.08h, tip);

                float4 shadowCoord = TransformWorldToShadowCoord(pWS);
                Light mainLight = GetMainLight(shadowCoord);
                half ndotl = saturate(dot(nWS, mainLight.direction)) * 0.72h + 0.28h;
                // Warm backlit translucent subsurface glow through grass blades
                half3 viewDir = normalize(GetWorldSpaceViewDir(pWS));
                half backLit = pow(saturate(dot(-mainLight.direction, viewDir)), 3.0h) * tip * 0.32h;

                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation + backLit);
                half3 ambient = SampleSH(nWS) * 0.78h;
                half3 litColor = grassCol * rootAo * (diffuse + ambient);
                litColor = MixFog(litColor, IN.fogFactor);
                return half4(litColor, 1.0h);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
