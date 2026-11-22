// The ground cut away to a depth, in the underground view's slice mode: the
// terrain mesh moved down, coloured by how hard the ground is there and blue
// below the water table, with a 10 m grid for scale. Lives under Resources so
// player builds always include it.
Shader "OpenSkylines/GroundCut"
{
    Properties
    {
        _BaseColor ("Ground colour", Color) = (0.45, 0.34, 0.24, 1)
        _WaterColor ("Below the water table", Color) = (0.20, 0.32, 0.45, 1)
        _WaterTable ("Water table elevation", Float) = 0
        _UseWaterTable ("Water table known", Float) = 1
        _Grid ("Grid spacing (m)", Float) = 10
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _WaterColor;
                float _WaterTable;
                float _UseWaterTable;
                float _Grid;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 n = normalize(input.normalWS);
                half3 albedo = _BaseColor.rgb;
                if (_UseWaterTable > 0.5 && input.positionWS.y < _WaterTable)
                {
                    albedo = lerp(albedo, _WaterColor.rgb, 0.55);
                }

                // Grid lines, a fixed fraction of a cell wide, fading with distance.
                float2 cell = input.positionWS.xz / max(_Grid, 0.1);
                float2 f = abs(frac(cell - 0.5) - 0.5) / max(fwidth(cell), 1e-4);
                float gridLine = 1.0 - saturate(min(f.x, f.y));
                albedo = lerp(albedo, albedo * 0.6, gridLine * 0.8);

                half lit = 0.6 + 0.4 * saturate(n.y);
                return half4(albedo * lit, 1.0);
            }
            ENDHLSL
        }

        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
