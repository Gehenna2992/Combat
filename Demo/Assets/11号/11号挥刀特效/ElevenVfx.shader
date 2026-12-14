Shader "Combat/Eleven Slash URP"
{
    Properties
    {
        _MainTex ("Main texture", 2D) = "white" {}
        _MaskTex ("Opacity mask", 2D) = "white" {}
        _NoiseTex ("Dissolve or flow", 2D) = "gray" {}
        [HDR] _Tint ("Tint", Color) = (1, 1, 1, 1)
        _ParticleTint ("Particle color weight", Range(0, 1)) = 1
        _Opacity ("Opacity", Range(0, 1)) = 1
        _MainChannel ("Main channel (RGBA = 0–3)", Range(0, 3)) = 0
        _AlphaChannel ("Opacity channel (RGBA = 0–3)", Range(0, 3)) = 0
        _MaskChannel ("Mask channel (RGBA = 0–3)", Range(0, 3)) = 0
        _Flow ("UV flow", Vector) = (0, 0, 0, 0)
        _Dissolve ("Dissolve over lifetime", Range(0, 1)) = 0
        _Warp ("UV distortion", Range(0, 0.3)) = 0
        _Refraction ("Screen refraction", Range(0, 0.03)) = 0
        _ClampMain ("Clamp main UV", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _Dst ("Destination blend", Float) = 10
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Name "Slash"
            Tags { "LightMode" = "UniversalForward" }
            Blend One [_Dst], One OneMinusSrcAlpha
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D(_MaskTex); SAMPLER(sampler_MaskTex);
            TEXTURE2D(_NoiseTex); SAMPLER(sampler_NoiseTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST, _MaskTex_ST, _NoiseTex_ST, _Tint, _Flow;
                float _Opacity, _MainChannel, _AlphaChannel, _MaskChannel, _ParticleTint;
                float _Dissolve, _Warp, _Refraction, _ClampMain;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float4 uvAndAge : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float3 uvAndAge : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.uvAndAge = input.uvAndAge.xyz;
                return output;
            }

            half Channel(half4 sample, float channel)
            {
                if (channel < 0.5) return sample.r;
                if (channel < 1.5) return sample.g;
                if (channel < 2.5) return sample.b;
                return sample.a;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.uvAndAge.xy;
                float age = saturate(input.uvAndAge.z);
                half2 noise = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex,
                    TRANSFORM_TEX(uv, _NoiseTex) + _Flow.xy * age).rg;
                half2 perturbation = noise - 0.5;
                float2 mainUV = TRANSFORM_TEX(uv, _MainTex) + perturbation * _Warp;
                mainUV = lerp(mainUV, clamp(mainUV, 0.001, 0.999), _ClampMain);
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, mainUV);
                half mask = Channel(SAMPLE_TEXTURE2D(_MaskTex, sampler_MaskTex, TRANSFORM_TEX(uv, _MaskTex)), _MaskChannel);
                half opacity = saturate(input.color.a * _Tint.a * _Opacity * mask * Channel(tex, _AlphaChannel));
                opacity *= lerp(1, smoothstep(0.02, 0.4, noise.r - age * 0.75), _Dissolve);
                if (_Refraction > 0)
                {
                    float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    half3 scene = SampleSceneColor(screenUV + perturbation * (_Refraction * opacity));
                    return half4(scene * opacity, opacity);
                }
                half intensity = lerp(0.5, 1, Channel(tex, _MainChannel));
                half3 particleTint = lerp(max(input.color.r, max(input.color.g, input.color.b)).xxx, input.color.rgb, _ParticleTint);
                return half4(particleTint * _Tint.rgb * (intensity * opacity), opacity);
            }
            ENDHLSL
        }
    }
}
