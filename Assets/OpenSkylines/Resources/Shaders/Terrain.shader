// Terrain colour from height and slope: sea floor, beach, grass, rock, snow,
// and the bare bank a play-time reservoir leaves as it falls (uv1.x, issue #392).
// Lives under Resources so player builds always include it.
Shader "OpenSkylines/Terrain"
{
    Properties
    {
        _SeaLevel ("Sea level", Float) = 0
        _SnowLine ("Snow line", Float) = 1800
        _OverlayTex ("Overlay", 2D) = "black" {}
        _OverlayRect ("Overlay origin (xy) and 1/size (zw)", Vector) = (0, 0, 1, 1)
        _OverlayStrength ("Overlay strength", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            // Chunk skirts are seen from either side.
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            // Cloud shadows: the main light's cookie (SkyLayersPresenter).
            #pragma multi_compile_fragment _ _LIGHT_COOKIES

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _SeaLevel;
                float _SnowLine;
                float4 _OverlayRect;
                float _OverlayStrength;
            CBUFFER_END

            // Sky and weather (SkyPresenter). _OsSkyActive is 0 in the menu and in tests.
            float _OsSkyActive;
            float _OsSnowLine;
            float _OsSnowCover;
            float _OsWetness;
            float4 _OsGrassTint;

            TEXTURE2D(_OverlayTex);
            SAMPLER(sampler_point_clamp);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                // x: bare bank of play-time water, 0 to 1 (TerrainRenderer sets it on every chunk).
                float2 uv1 : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                float bank : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.fogFactor = ComputeFogFactor(position.positionCS.z);
                output.bank = saturate(input.uv1.x);
                return output;
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(0.1031, 0.1030));
                p += dot(p, p.yx + 33.33);
                return frac((p.x + p.y) * p.x);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x),
                            lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 n = normalize(input.normalWS);
                float h = input.positionWS.y - _SeaLevel;
                float slope = 1.0 - n.y;
                float2 xz = input.positionWS.xz;
                float variation = ValueNoise(xz * 0.02) * 0.6 + ValueNoise(xz * 0.13) * 0.4;

                half3 seabed = lerp(half3(0.42, 0.40, 0.32), half3(0.20, 0.24, 0.22), saturate(-h / 30.0));
                half3 sand = half3(0.76, 0.70, 0.52);
                half3 grass = lerp(half3(0.30, 0.44, 0.20), half3(0.40, 0.50, 0.24), variation);
                half3 highGrass = half3(0.36, 0.40, 0.25);
                half3 rock = lerp(half3(0.42, 0.40, 0.37), half3(0.52, 0.50, 0.47), variation);
                half3 snow = half3(0.93, 0.94, 0.97);

                bool sky = _OsSkyActive > 0.5;
                // The season's grass (green when wet, straw in a dry summer) and the weather's snow line.
                grass *= sky ? _OsGrassTint.rgb : half3(1, 1, 1);
                highGrass *= sky ? lerp(half3(1, 1, 1), _OsGrassTint.rgb, 0.5) : half3(1, 1, 1);
                float snowLine = sky ? min(_SnowLine, max(_OsSnowLine, 0.0)) : _SnowLine;

                half3 albedo = lerp(grass, highGrass, saturate(h / max(_SnowLine, 1.0)));
                albedo = lerp(sand, albedo, smoothstep(0.5, 3.0 + variation * 2.0, h));
                albedo = lerp(albedo, rock, smoothstep(0.35, 0.55, slope + variation * 0.08));
                float snowAmount = smoothstep(snowLine - 150.0, snowLine + 150.0, h + variation * 120.0) * (1.0 - smoothstep(0.45, 0.65, slope));
                // Snow lying in the lowlands after a snowfall, patchy where it is thin.
                float lying = sky ? saturate(_OsSnowCover * 1.6 - variation * 0.6) * (1.0 - smoothstep(0.5, 0.7, slope)) : 0.0;
                snowAmount = max(snowAmount, h > 0.3 ? lying : 0.0);
                albedo = lerp(albedo, snow, snowAmount);
                albedo = h < 0.0 ? seabed : albedo;
                // Ground a reservoir covers when full but not now: bare, silty bank, no grass or snow.
                half3 bankMud = lerp(half3(0.47, 0.42, 0.34), half3(0.38, 0.34, 0.28), variation);
                albedo = lerp(albedo, bankMud, smoothstep(0.0, 0.25, input.bank));
                // Wet ground is darker.
                albedo *= sky ? 1.0 - 0.25 * _OsWetness * (1.0 - snowAmount) : 1.0;
                // Flat colours read as pastel under URP's bright ambient; deepen them.
                albedo *= 0.72;

                // Map overlay (land-use plan and the like), one texel per layer cell.
                if (_OverlayStrength > 0.0)
                {
                    float2 uv = (input.positionWS.xz - _OverlayRect.xy) * _OverlayRect.zw;
                    half4 overlay = SAMPLE_TEXTURE2D(_OverlayTex, sampler_point_clamp, uv);
                    albedo = lerp(albedo, overlay.rgb * 0.8, overlay.a * _OverlayStrength);
                }

                Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                #if defined(_LIGHT_COOKIES)
                    light.color *= SampleMainLightCookie(input.positionWS);
                #endif
                half3 ambient = SampleSH(n);
                half diffuse = saturate(dot(n, light.direction));
                half3 color = albedo * (ambient + light.color * diffuse * light.shadowAttenuation);
                color = MixFog(color, input.fogFactor);
                return half4(color, 1.0);
            }
            ENDHLSL
        }

        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
