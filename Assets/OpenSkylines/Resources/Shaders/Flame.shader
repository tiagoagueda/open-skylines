// Flames of a burning building (#391): camera-facing tongues of fire,
// additive and unlit, so they glow by day and by night. Instanced; each
// tongue's instance matrix carries it: the translation is its centre, the
// length of the X column its half width, of the Y column its half height and
// of the Z column its brightness (0 to 1). The quad turns about the world's
// up axis to face the camera, so flames always stand upright. See
// Presentation/Buildings/DamageView.cs. Lives under Resources so player
// builds always include it.
Shader "OpenSkylines/Flame"
{
    Properties
    {
        _Intensity ("Intensity", Float) = 2.2
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Flame"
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
                float _Intensity;
            CBUFFER_END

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
                float brightness : TEXCOORD1;
                float fogFactor : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                float halfWidth = length(TransformObjectToWorld(float3(1, 0, 0)) - centre);
                float halfHeight = length(TransformObjectToWorld(float3(0, 1, 0)) - centre);
                float brightness = length(TransformObjectToWorld(float3(0, 0, 1)) - centre);

                // Upright: across the camera's view, up the world's.
                float3 toEye = GetCameraPositionWS() - centre;
                float3 right = normalize(cross(float3(0, 1, 0), toEye) + float3(1e-4, 0, 0));
                float3 positionWS = centre + right * input.positionOS.x * halfWidth + float3(0, 1, 0) * input.positionOS.y * halfHeight;

                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = input.uv;
                output.brightness = brightness;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // A tongue: round at the foot, narrowing to a point at the top.
                float2 p = input.uv * 2.0 - 1.0;
                float up = saturate(p.y * 0.5 + 0.5);
                float narrow = max(0.08, 1.0 - up * 0.85);
                float r = length(float2(p.x / narrow, p.y));
                float body = pow(saturate(1.0 - r), 1.4);
                // White-yellow in the heart, orange then deep red at the edges and the tip.
                half3 heart = half3(1.0, 0.86, 0.48);
                half3 edge = half3(1.0, 0.30, 0.04);
                half3 colour = lerp(edge, heart, saturate(body * 1.6 - up * 0.6));
                colour *= body * input.brightness * _Intensity;
                // Fog dims the glow with distance, but keeps it from going grey.
                colour *= saturate(input.fogFactor * 0.8 + 0.2);
                return half4(colour, 1.0);
            }
            ENDHLSL
        }
    }
}
