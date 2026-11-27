// Chimney smoke and steam (#382): soft camera-facing puffs, alpha-blended,
// instanced. Each puff's instance matrix carries it: the translation is the
// puff's centre, the length of the X column its radius, of the Y column its
// opacity and of the Z column its shade (0 soot black, 1 white steam); see
// Presentation/Assets/PlumeView.cs. Lit by the sun and the sky's ambient
// light, fogged with distance. Lives under Resources so player builds always
// include it.
Shader "OpenSkylines/Plume"
{
    Properties
    {
        _Softness ("Edge softness", Float) = 1.6
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Plume"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Softness;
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
                half4 colour : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                float seed : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                float radius = length(TransformObjectToWorld(float3(1, 0, 0)) - centre);
                float opacity = length(TransformObjectToWorld(float3(0, 1, 0)) - centre);
                float shade = length(TransformObjectToWorld(float3(0, 0, 1)) - centre);

                float3 right = UNITY_MATRIX_V[0].xyz;
                float3 up = UNITY_MATRIX_V[1].xyz;
                float3 positionWS = centre + (right * input.positionOS.x + up * input.positionOS.y) * radius;

                // Sunlit from above, the sky's light all round; smoke stays grey at noon and dark at night.
                Light sun = GetMainLight();
                half3 ambient = SampleSH(half3(0, 1, 0));
                half3 light = sun.color * saturate(sun.direction.y * 0.6 + 0.4) * 0.85 + ambient;
                half3 albedo = lerp(half3(0.16, 0.15, 0.15), half3(0.95, 0.96, 0.98), shade);

                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = input.uv;
                output.colour = half4(albedo * light, opacity);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                output.seed = frac(dot(floor(centre * 0.5), float3(0.131, 0.517, 0.373)));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                // A lumpy edge: the puff's outline wobbles by an angle-based ripple of its own.
                float angle = atan2(p.y, p.x);
                float s = input.seed * 6.2832;
                float edge = 1.0 + 0.10 * sin(angle * 3.0 + s) + 0.07 * sin(angle * 5.0 - s * 2.0);
                float r = length(p) / edge;
                float body = pow(saturate(1.0 - r * r), _Softness);
                // Thicker at the middle, a little darker underneath.
                half3 colour = input.colour.rgb * (0.85 + 0.15 * saturate(p.y * 0.5 + 0.5));
                half alpha = input.colour.a * body;
                clip(alpha - 0.003);
                colour = MixFog(colour, input.fogFactor);
                return half4(colour, alpha);
            }
            ENDHLSL
        }
    }
}
