// Things below ground in the underground view: lit where nothing is in front
// of them, and seen through the ground (and anything else in front) as a
// fainter ghost. Lives under Resources so player builds always include it.
Shader "OpenSkylines/Underground"
{
    Properties
    {
        _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _GhostAlpha ("Seen-through opacity", Range(0, 1)) = 0.55
    }

    SubShader
    {
        // After the opaque city, so the ground and roads are already in the depth buffer.
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+50" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _GhostAlpha;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 normalWS : TEXCOORD0;
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            return output;
        }

        half3 Shade(Varyings input)
        {
            float3 n = normalize(input.normalWS);
            Light light = GetMainLight();
            // Below ground there is no sun: a soft light from above, and the faces apart by their normal.
            half lit = 0.55 + 0.30 * saturate(n.y) + 0.15 * saturate(dot(n, light.direction));
            return _BaseColor.rgb * lit;
        }
        ENDHLSL

        Pass
        {
            Name "Visible"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target
            {
                return half4(Shade(input), 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "SeenThrough"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite Off
            ZTest Greater
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings input) : SV_Target
            {
                half3 c = lerp(Shade(input), half3(1, 1, 1), 0.15);
                return half4(c, _GhostAlpha);
            }
            ENDHLSL
        }
    }
}
