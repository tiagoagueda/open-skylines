// Lit windows at night: drawn additively over a building's window glass
// (same mesh, same instances), after the opaque city. Which windows are lit
// follows OpenSkylines.Core.Assets.LitWindows: the hour's share for the
// building's use (_OsWindowShares, set by the sky view), varied per building
// by where it stands, and a hash per window under that share, so the same
// windows stay lit. A window's hash comes from the model (uv2.y, written at
// load, one per window box); a band of glass (generated buildings: minus
// the floor's seed in uv2.y) is cut into 2.6 m windows. uv2.x, when
// above 0, overrides the material's use (generated buildings of mixed use).
// Lives under Resources so player builds always include it.
Shader "OpenSkylines/WindowGlow"
{
    Properties
    {
        _WindowUse ("Use (1 home, 2 office, 3 shop, 4 industry)", Float) = 1
        _Intensity ("Intensity", Float) = 1.4
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "WindowGlow"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Back
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _WindowUse;
                float _Intensity;
            CBUFFER_END

            float4 _OsWindowShares;   // lit share by use: home, office, shop, industry
            float _OsDarkness;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv2 : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
                float building : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            // Wang's hash, as LitWindows.Hash.
            uint WangHash(uint x)
            {
                x = (x ^ 61u) ^ (x >> 16);
                x *= 9u;
                x ^= x >> 4;
                x *= 0x27d4eb2du;
                x ^= x >> 15;
                return x;
            }

            float Hash01(uint x) { return (WangHash(x) & 0xFFFFFFu) / 16777216.0; }

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionWS = positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv2 = input.uv2;
                // The building's seed from where the instance stands, as LitWindows.BuildingSeed.
                float3 origin = TransformObjectToWorld(float3(0, 0, 0));
                uint b = WangHash(uint(int(floor(origin.x * 10.0))) * 73856093u ^ uint(int(floor(origin.z * 10.0))) * 19349663u) & 0xFFFFFFu;
                output.building = (float)b;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float dark = saturate((_OsDarkness - 0.25) / 0.6);
                float glow = dark * dark * (3.0 - 2.0 * dark);
                float3 n = normalize(input.normalWS);
                // Only the panes facing out: not the tops and sills of window boxes.
                if (glow <= 0.0 || abs(n.y) > 0.5)
                {
                    return half4(0, 0, 0, 0);
                }

                int use = input.uv2.x > 0.5 ? (int)round(input.uv2.x) : (int)round(_WindowUse);
                use = clamp(use, 1, 4);
                float share = use == 1 ? _OsWindowShares.x : use == 2 ? _OsWindowShares.y : use == 3 ? _OsWindowShares.z : _OsWindowShares.w;

                uint building = (uint)input.building;
                share = saturate(share * (0.7 + 0.6 * Hash01(building ^ 0x9e3779b9u)));

                uint window;
                float frame = 1.0;
                if (input.uv2.y > 0.5)
                {
                    // One window box, its seed written at load.
                    window = (uint)round(input.uv2.y);
                }
                else
                {
                    // A band of glass (minus its seed in uv2.y, or none: a row a world 3 m), cut into 2.6 m windows along the wall.
                    float2 along2 = normalize(float2(-n.z, n.x) + 1e-5);
                    float along = dot(input.positionWS.xz, along2) / 2.6;
                    uint band = input.uv2.y < -0.5 ? (uint)round(-input.uv2.y) : uint(int(floor(input.positionWS.y / 3.0)));
                    uint h = WangHash(uint(int(floor(along))) * 73856093u ^ band * 19349663u);
                    window = (h & 0xFFFFu) + 1u;
                    float f = frac(along);
                    frame = step(0.12, f) * step(f, 0.88);
                }

                if (Hash01(window ^ building) >= share)
                {
                    return half4(0, 0, 0, 0);
                }

                // Warm lamps at home, cool tubes in offices, bright white shops; each window a little different.
                half3 colour = use == 1 ? half3(1.0, 0.70, 0.40) : use == 2 ? half3(0.80, 0.88, 1.0) : use == 3 ? half3(1.0, 0.92, 0.75) : half3(0.95, 0.85, 0.62);
                float vary = 0.65 + 0.35 * Hash01(window * 7919u + 13u);
                half3 color = colour * (_Intensity * glow * vary * frame);
                // Fog dims the glow with distance, but keeps it from going grey.
                color *= saturate(input.fogFactor * 0.8 + 0.2);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
