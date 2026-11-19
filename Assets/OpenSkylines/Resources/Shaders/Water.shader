// Sea surface: translucent blue with sun glint and a brighter rim at grazing angles.
Shader "OpenSkylines/Water"
{
    Properties
    {
        _ShallowColor ("Colour", Color) = (0.16, 0.38, 0.52, 0.72)
        _DeepColor ("Colour at grazing angles", Color) = (0.48, 0.62, 0.72, 0.9)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _DeepColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float fogFactor : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.fogFactor = ComputeFogFactor(position.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 view = normalize(GetCameraPositionWS() - input.positionWS);
                float3 n = float3(0, 1, 0);
                float fresnel = pow(1.0 - saturate(dot(view, n)), 4.0);
                half4 color = lerp(_ShallowColor, _DeepColor, fresnel);

                Light light = GetMainLight();
                float3 halfway = normalize(light.direction + view);
                half glint = pow(saturate(dot(n, halfway)), 400.0) * 2.0;
                color.rgb = color.rgb * (SampleSH(n) + light.color * 0.6) + light.color * glint;
                color.rgb = MixFog(color.rgb, input.fogFactor);
                return color;
            }
            ENDHLSL
        }
    }
}
