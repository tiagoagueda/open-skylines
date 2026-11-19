// Glow of street lamps at night: a soft pool of light on the road under each
// lamp, and the lamp's own bright head facing the camera. Additive, instanced,
// faded in and out with _OsStreetLights from the sky. Lives under Resources so
// player builds always include it.
Shader "OpenSkylines/LampGlow"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.82, 0.6, 1)
        _Intensity ("Intensity", Float) = 1
        _Billboard ("Face the camera", Float) = 0
        _Falloff ("Falloff", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Glow"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Intensity;
                float _Billboard;
                float _Falloff;
            CBUFFER_END

            float _OsStreetLights;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float fogFactor : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 positionWS;
                if (_Billboard > 0.5)
                {
                    // Quad corners spread along the camera's right and up, scaled by the instance's scale.
                    float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                    float size = length(TransformObjectToWorld(float3(1, 0, 0)) - centre);
                    float3 right = UNITY_MATRIX_V[0].xyz;
                    float3 up = UNITY_MATRIX_V[1].xyz;
                    positionWS = centre + (right * input.positionOS.x + up * input.positionOS.y) * size;
                }
                else
                {
                    positionWS = TransformObjectToWorld(input.positionOS.xyz);
                }

                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = input.uv;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float r = length(input.uv * 2.0 - 1.0);
                float glow = pow(saturate(1.0 - r), _Falloff);
                half3 color = _Color.rgb * glow * _Intensity * _OsStreetLights;
                // Fog dims the glow with distance, but keeps it from going grey.
                color *= saturate(input.fogFactor * 0.8 + 0.2);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
