Shader "VELO/URP/AnimatedWater"
{
    Properties
    {
        _ShallowColor ("Shallow Color", Color) = (0.12, 0.44, 0.62, 0.92)
        _DeepColor ("Deep Color", Color) = (0.04, 0.19, 0.34, 0.96)
        _RippleSpeed ("Ripple Speed", Float) = 0.65
        _RippleScale ("Ripple Scale", Float) = 0.18
        _SpecularPower ("Specular Power", Float) = 96.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off

        Pass
        {
            Name "WaterForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _DeepColor;
                float _RippleSpeed;
                float _RippleScale;
                float _SpecularPower;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half   fogFactor  : TEXCOORD1;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 p = IN.positionWS.xz * _RippleScale;
                float t = _Time.y * _RippleSpeed;

                // Dual scrolling sine ripples for crisp alpine lake / river reflections
                float w1 = sin(p.x * 2.1 + t * 1.4) * cos(p.y * 1.9 - t * 1.1);
                float w2 = sin((p.x - p.y) * 3.4 - t * 1.9) * 0.5;
                float3 normalWS = normalize(float3((w1 + w2) * 0.14, 1.0, (w1 - w2) * 0.14));

                float3 viewDir = normalize(GetWorldSpaceViewDir(IN.positionWS));
                half fresnel = pow(1.0h - saturate(dot(normalWS, viewDir)), 3.0h);

                Light mainLight = GetMainLight();
                float3 halfDir = normalize(mainLight.direction + viewDir);
                half spec = pow(saturate(dot(normalWS, halfDir)), (half)_SpecularPower);

                half3 baseCol = lerp(_DeepColor.rgb, _ShallowColor.rgb, fresnel * 0.75h + 0.25h);
                half3 skyRefl = SampleSH(reflect(-viewDir, normalWS)) * 0.9h;
                half3 col = lerp(baseCol, skyRefl, fresnel * 0.65h) + mainLight.color * spec * 1.15h;

                col = MixFog(col, IN.fogFactor);
                return half4(col, lerp(_DeepColor.a, 0.98h, fresnel));
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
