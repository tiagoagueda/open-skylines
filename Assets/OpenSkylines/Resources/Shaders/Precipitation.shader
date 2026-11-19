// Rain streaks and snowflakes for the weather particles: alpha blended,
// tinted by the particle colour, soft round flakes or thin streaks drawn from
// the quad's UV, lit by the ambient light so they darken at night. Lives under
// Resources so player builds always include it.
Shader "OpenSkylines/Precipitation"
{
    Properties
    {
        _Streak ("Streak (1) or flake (0)", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Precipitation"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Streak;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float shape = _Streak > 0.5
                    ? saturate(1.0 - abs(p.x) * 1.2) * saturate(1.0 - p.y * p.y)
                    : saturate(1.0 - dot(p, p));
                Light light = GetMainLight();
                half3 lit = SampleSH(half3(0, 1, 0)) + light.color * 0.6;
                return half4(input.color.rgb * lit, input.color.a * shape);
            }
            ENDHLSL
        }
    }
}
