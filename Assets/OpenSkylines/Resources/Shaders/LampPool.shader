// The pool of light under a street lamp at night, as a light volume: each
// instance is a box around the lamp (x and z the pool's radius, y from below
// the road to the lamp head), drawn from the inside faces whatever is in
// front, and it brightens whatever surface the scene depth puts inside the
// box: the road, the kerb, the pavement, a car. So the light follows slopes,
// cambers and junctions with no seams where a flat glow quad would have been
// cut by the road. Needs the camera depth texture, which StreetLampPresenter
// turns on at night. Additive, instanced, faded with _OsStreetLights. Lives
// under Resources so player builds always include it.
Shader "OpenSkylines/LampPool"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.78, 0.52, 1)
        _Intensity ("Intensity", Float) = 0.22
        _Falloff ("Falloff", Float) = 1.6
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Pool"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest Always
            Cull Front

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Intensity;
                float _Falloff;
            CBUFFER_END

            float _OsStreetLights;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                // The box: centre, and its half sizes (x: the pool's radius, y: half its height).
                nointerpolation float3 centre : TEXCOORD0;
                nointerpolation float2 halfSize : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                output.centre = centre;
                output.halfSize = float2(length(TransformObjectToWorld(float3(1, 0, 0)) - centre),
                                         length(TransformObjectToWorld(float3(0, 1, 0)) - centre));
                output.positionCS = TransformWorldToHClip(TransformObjectToWorld(input.positionOS.xyz));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.positionCS.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(uv);
                #if !UNITY_REVERSED_Z
                depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
                #endif
                float3 surface = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);

                float3 local = surface - input.centre;
                float r = length(local.xz) / max(input.halfSize.x, 0.001);
                float h = abs(local.y) / max(input.halfSize.y, 0.001);
                // Soft at the top and bottom of the box too, so nothing shows a cut.
                float glow = pow(saturate(1.0 - r), _Falloff) * saturate((1.0 - h) * 4.0);
                half3 color = _Color.rgb * glow * _Intensity * _OsStreetLights;

                // Fog dims the glow with distance, but keeps it from going grey.
                float4 clip = TransformWorldToHClip(surface);
                color *= saturate(ComputeFogFactor(clip.z) * 0.8 + 0.2);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
