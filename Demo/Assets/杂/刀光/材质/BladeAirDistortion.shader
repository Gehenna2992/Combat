Shader "Combat/Blade Air Distortion"
{
    Properties
    {
        _Distortion ("Refraction (pixels at 1080p)", Range(0, 32)) = 22
        _RadialBlur ("Radial Blur (pixels at 1080p)", Range(0, 36)) = 24
        _Opacity ("Blend Strength", Range(0, 1)) = 0.96
        _AirEdgeContrast ("Air Edge Contrast", Range(0, 0.4)) = 0.2
        [HideInInspector] _SweepOpacity ("Sweep Opacity", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-25" "RenderType" = "Transparent" }
        Pass
        {
            Name "Blade Air Distortion"
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Distortion;
                float _RadialBlur;
                half _Opacity;
                half _AirEdgeContrast;
                half _SweepOpacity;
            CBUFFER_END

            struct Attributes
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                if (any(_CameraOpaqueTexture_TexelSize.zw <= 1.0)) return 0;

                float along = input.uv.x;
                float across = input.uv.y;
                float trailingFade = smoothstep(0.0, 0.44, along);
                float leadingFade = 1.0 - smoothstep(0.78, 1.0, along);
                float band = smoothstep(0.0, 0.32, across) * (1.0 - smoothstep(0.80, 1.0, across));
                float envelope = band * trailingFade * leadingFade;

                // Along is constant across each blade segment. Its screen-space
                // contour points along the projected blade, the radius of the fan.
                float2 alongGradient = float2(ddx(along), ddy(along));
                float2 acrossGradient = float2(ddx(across), ddy(across));
                float2 radial = float2(-alongGradient.y, alongGradient.x);
                radial *= rsqrt(max(dot(radial, radial), 1e-12));
                radial *= dot(radial, acrossGradient) < 0.0 ? -1.0 : 1.0;
                float2 screenStep = radial * (_ScaledScreenParams.y / 1080.0) / _ScaledScreenParams.xy;

                // Opposing bands bend the background in both directions as the blade passes.
                float ripple = sin(across * 11.0 - along * 3.6)
                    + 0.24 * sin(across * 24.0 + along * 8.0);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.position);
                float2 center = screenUV + screenStep * (_Distortion * ripple * envelope);
                float2 blur = screenStep * (_RadialBlur * envelope);
                half3 centerColor = SampleSceneColor(center);
                half3 innerColor = SampleSceneColor(center - blur);
                half3 outerColor = SampleSceneColor(center + blur);
                half3 scene = centerColor * 0.26;
                scene += (SampleSceneColor(center - blur * 0.33) + SampleSceneColor(center + blur * 0.33)) * 0.20;
                scene += (SampleSceneColor(center - blur * 0.66) + SampleSceneColor(center + blur * 0.66)) * 0.12;
                scene += (innerColor + outerColor) * 0.05;

                // A soft pressure edge stays visible where refraction has no background detail to bend.
                half3 colorVariation = abs(innerColor - centerColor) + abs(outerColor - centerColor);
                half backgroundContrast = dot(colorVariation, half3(0.2126, 0.7152, 0.0722));
                half edgeStrength = _AirEdgeContrast * lerp(1.0h, 0.35h, smoothstep(0.035h, 0.18h, backgroundContrast));
                float edge = across + ripple * 0.03;
                half compression = smoothstep(0.68, 0.83, edge) * (1.0 - smoothstep(0.86, 0.99, edge));
                half wake = smoothstep(0.43, 0.60, edge) * (1.0 - smoothstep(0.66, 0.80, edge));
                scene *= 1.0h - edgeStrength * wake;
                scene += 0.25h * edgeStrength * compression;

                return half4(scene, _Opacity * _SweepOpacity * envelope);
            }
            ENDHLSL
        }
    }
}
