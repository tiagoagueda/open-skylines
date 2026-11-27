// The moon's disc (SkyLayersPresenter): a quad facing the camera in the
// moon's direction (_MoonDir), drawn on the far plane after the skybox and
// the stars. Lit as a half sphere by the sun's direction in the disc's own
// frame (_MoonSun: x right, y up, z towards the viewer), which gives the
// phase and which side is lit; a faint earthshine on the dark side at night;
// darker seas. Clouds of the cloud layer hide it. Lives under Resources so
// player builds always include it.
Shader "OpenSkylines/Moon"
{
    Properties
    {
        _MoonColor ("Colour", Color) = (0.96, 0.94, 0.88, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-399" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" "PreviewType" = "Skybox" }

        Pass
        {
            Name "Moon"
            Tags { "LightMode" = "UniversalForward" }
            // Premultiplied: the lit side covers the sky behind, by day and by night.
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _MoonDir;    // xyz: towards the moon
                float4 _MoonSun;    // xyz: the sun in the disc's frame
                float4 _MoonParams; // x: tan of the disc's radius, y: opacity, z: earthshine, w: brightness
                half4 _MoonColor;
            CBUFFER_END

            // Cloud layer (SkyLayersPresenter): a = density; map = (1 / tile size, drift x, drift z, cover).
            TEXTURE2D(_OsCloudTex);
            SAMPLER(sampler_OsCloudTex);
            float4 _OsCloudMap;
            float _OsCloudActive;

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

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 dir : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 dir = normalize(_MoonDir.xyz);
                // The same frame as NightSky.MoonSunInDiscFrame: right = up × forward, up = forward × right.
                float3 right = cross(float3(0, 1, 0), dir);
                right = dot(right, right) < 1e-8 ? float3(1, 0, 0) : normalize(right);
                float3 up = cross(dir, right);
                float3 p = dir + (right * input.uv.x + up * input.uv.y) * _MoonParams.x;
                float4 positionCS = TransformWorldToHClip(_WorldSpaceCameraPos + p * 100.0);
                #if UNITY_REVERSED_Z
                    positionCS.z = positionCS.w * 1e-6;
                #else
                    positionCS.z = positionCS.w * (1.0 - 1e-6);
                #endif
                output.positionCS = positionCS;
                output.uv = input.uv;
                output.dir = dir;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float r2 = dot(input.uv, input.uv);
                float r = sqrt(r2);
                float edge = saturate((1.0 - r) / max(fwidth(r), 1e-4));
                if (edge <= 0.0)
                {
                    discard;
                }

                float3 n = float3(input.uv, sqrt(saturate(1.0 - r2)));
                half lit = smoothstep(-0.04, 0.08, dot(n, _MoonSun.xyz));
                // Seas: a few darker patches; a slightly darker limb.
                float seas = smoothstep(0.5, 0.75, ValueNoise(input.uv * 2.3 + 7.0) * 0.7 + ValueNoise(input.uv * 6.1) * 0.3);
                half3 surface = _MoonColor.rgb * (1.0 - 0.3 * seas) * (0.82 + 0.18 * n.z);

                half earthshine = _MoonParams.z;
                half cover = edge * _MoonParams.y * CloudClear(input.dir);
                half3 color = surface * (lit * _MoonParams.w + earthshine * (1.0 - lit));
                half alpha = max(lit, earthshine);
                return half4(color * cover, alpha * cover);
            }
            ENDHLSL
        }
    }
}
