Shader "Combat/BladeTrail"
{
    Properties
    {
        _CoreTint ("Core Color", Color) = (1, 1, 1, 1)
        _GlowTint ("Glow Color", Color) = (1, 1, 1, 1)
        _Brightness ("Brightness", Range(0, 4)) = 1
        _Detail ("Edge and Filaments", Range(0, 1)) = 0
        [Toggle(_SPARK)] _Spark ("Spark Shape", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Name "BladeTrail"
            Cull Off
            ZWrite Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local _SPARK
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _CoreTint;
                half4 _GlowTint;
                half _Brightness;
                half _Detail;
                float _Spark;
            CBUFFER_END

            struct Attributes
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                #if defined(_SPARK)
                    float2 sparkUV = input.uv * 2.0 - 1.0;
                    float diamond = abs(sparkUV.x) + abs(sparkUV.y);
                    half spark = 1.0 - smoothstep(0.0, 1.0, diamond);
                    half alpha = spark * input.color.a;
                    half3 light = lerp(_GlowTint.rgb, _CoreTint.rgb, spark);
                    return half4(light * input.color.rgb * alpha * _Brightness, alpha * 0.55);
                #else
                    float u = input.uv.x;
                    float v = input.uv.y;
                    // The third row of vertices feathers outward from the blade tip at v = .86.
                    half body = smoothstep(0.0, 0.76, v) * (1.0 - smoothstep(0.81, 1.0, v));
                    half edge = smoothstep(0.65, 0.86, v) * (1.0 - smoothstep(0.86, 1.0, v));
                    float innerPath = lerp(0.74, 0.48, smoothstep(0.10, 1.0, u));
                    half filament = 1.0 - smoothstep(0.008, 0.043, abs(v - innerPath));
                    float finePath = innerPath - 0.20 + 0.028 * sin(u * 17.0);
                    half fine = 1.0 - smoothstep(0.005, 0.025, abs(v - finePath));
                    half gaps = smoothstep(0.12, 0.78, 0.5 + 0.5 * sin(u * 32.0));
                    half filaments = filament * _Detail * 0.29 + fine * _Detail * _Detail * gaps * 0.27;

                    float front = lerp(0.88, 1.0, saturate(v / 0.86));
                    half envelope = smoothstep(0.0, 0.61, u) * (1.0 - smoothstep(front - 0.13, front, u));
                    half coverage = saturate(body * lerp(0.26, 0.49, _Detail) + edge * 0.73 + filaments);
                    half3 light = _GlowTint.rgb * (body * lerp(0.30, 0.66, _Detail) + filaments)
                        + _CoreTint.rgb * (edge * 0.83 + filaments * 0.31);
                    return half4(light * envelope * _Brightness, coverage * envelope);
                #endif
            }
            ENDHLSL
        }
    }
}

