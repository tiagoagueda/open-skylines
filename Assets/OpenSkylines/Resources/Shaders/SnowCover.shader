// Snow lying on roofs and other upward faces of buildings, props and trees
// (#387): drawn blended over a model's surfaces (same mesh, same instances)
// while snow lies, by OpenSkylines.Presentation.Assets.SeasonalModels.
// Follows the terrain's snow: the weather's lying snow (_OsSnowCover,
// patchy where it is thin) and the snow line (_OsSnowLine), both set by the
// sky view; only faces turned up hold it, so walls stay bare. Off while the
// sky does not run (_OsSkyActive 0: the menu, the asset editor, tests).
// Lives under Resources so player builds always include it.
Shader "OpenSkylines/SnowCover"
{
    Properties
    {
        _Opacity ("Opacity", Float) = 0.95
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-30" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "SnowCover"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Opacity;
            CBUFFER_END

            // Sky and weather (SkyPresenter).
            float _OsSkyActive;
            float _OsSnowCover;
            float _OsSnowLine;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float fogFactor : TEXCOORD2;
            };

            float Hash(float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
            }

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionWS = positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                if (_OsSkyActive < 0.5)
                {
                    return half4(0, 0, 0, 0);
                }

                float3 n = normalize(input.normalWS);
                // Roofs up to about 55 degrees hold snow; walls and steeper slopes shed it.
                float up = smoothstep(0.4, 0.75, n.y);
                float variation = ValueNoise(input.positionWS.xz * 0.35) * 0.7 + ValueNoise(input.positionWS.xz * 1.7) * 0.3;
                // As on the terrain: lying snow, patchy where it is thin, and the snow line's.
                float lying = saturate(_OsSnowCover * 1.6 - variation * 0.6);
                float high = smoothstep(_OsSnowLine - 150.0, _OsSnowLine + 150.0, input.positionWS.y + variation * 120.0);
                float amount = max(lying, high) * up;
                if (amount <= 0.01)
                {
                    return half4(0, 0, 0, 0);
                }

                // The terrain's snow colour, deepened as the terrain's is.
                half3 albedo = half3(0.93, 0.94, 0.97) * 0.72;
                Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half3 ambient = SampleSH(n);
                half diffuse = saturate(dot(n, light.direction));
                half3 color = albedo * (ambient + light.color * diffuse * light.shadowAttenuation);
                color = MixFog(color, input.fogFactor);
                return half4(color, saturate(amount * _Opacity));
            }
            ENDHLSL
        }
    }
}
