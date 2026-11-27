// The star field (SkyLayersPresenter): one camera-facing quad per star, a
// few pixels wide whatever the zoom, drawn on the far plane right after the
// skybox so the city hides them. Vertex positions are equatorial unit
// vectors; _StarRotation turns them into the sky over the map for its
// latitude and the sidereal time. Fades with twilight and haze (_Fade), near
// the horizon, and where the cloud layer (_OsCloudTex) covers them. Lives
// under Resources so player builds always include it.
Shader "OpenSkylines/Stars"
{
    Properties
    {
        _Fade ("Fade", Float) = 1
        _PixelSize ("Pixel size", Float) = 1.4
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-400" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" "PreviewType" = "Skybox" }

        Pass
        {
            Name "Stars"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4x4 _StarRotation;
                float _Fade;
                float _PixelSize;
            CBUFFER_END

            // Cloud layer (SkyLayersPresenter): a = density; map = (1 / tile size, drift x, drift z, cover).
            TEXTURE2D(_OsCloudTex);
            SAMPLER(sampler_OsCloudTex);
            float4 _OsCloudMap;
            float _OsCloudActive;

            // Share of the sky clear in a direction: the cloud layer where it is
            // overhead enough to place, its average towards the horizon.
            float CloudClear(float3 dir)
            {
                if (_OsCloudActive < 0.5)
                {
                    return 1.0;
                }

                float height = max(1500.0 - _WorldSpaceCameraPos.y, 300.0);
                float2 p = _WorldSpaceCameraPos.xz + dir.xz * (height / max(dir.y, 0.03));
                float density = SAMPLE_TEXTURE2D_LOD(_OsCloudTex, sampler_OsCloudTex, (p - _OsCloudMap.yz) * _OsCloudMap.x, 0).a;
                return lerp(1.0 - _OsCloudMap.w, 1.0 - density, smoothstep(0.04, 0.25, dir.y));
            }

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 dir = normalize(mul((float3x3)_StarRotation, input.positionOS));
                float4 positionCS = TransformWorldToHClip(_WorldSpaceCameraPos + dir * 100.0);
                half brightness = input.color.a;
                // A few pixels across, brighter stars a little larger.
                float size = _PixelSize * (0.8 + 1.6 * brightness);
                positionCS.xy += input.uv * size * 2.0 * positionCS.w / _ScreenParams.xy;
                #if UNITY_REVERSED_Z
                    positionCS.z = positionCS.w * 1e-6;
                #else
                    positionCS.z = positionCS.w * (1.0 - 1e-6);
                #endif

                // Low stars dim through more air and haze; gently twinkle.
                float horizon = smoothstep(0.0, 0.12, dir.y);
                float twinkle = 1.0 + 0.18 * sin(_Time.y * 2.7 + dot(input.positionOS, float3(171.3, 289.1, 97.7)));
                output.positionCS = horizon > 0.0 ? positionCS : float4(0, 0, -2, 1);
                output.uv = input.uv;
                output.color = input.color.rgb * (brightness * _Fade * horizon * twinkle * CloudClear(dir));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float r2 = dot(input.uv, input.uv);
                half glow = exp(-r2 * 4.0) * step(r2, 1.0);
                return half4(input.color * glow, 0.0);
            }
            ENDHLSL
        }
    }
}
