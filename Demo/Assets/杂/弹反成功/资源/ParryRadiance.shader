Shader "CombatFX/ParryRadiance"
{
    Properties
    {
        _MainTex ("亮度遮罩", 2D) = "white" {}
        _Intensity ("亮度", Range(0,8)) = 2
        _DepthBiasMeters ("镜头方向深度补偿（米）", Range(0,0.8)) = 0.42
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+20" "IgnoreProjector"="True" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off ZWrite Off ZTest LEqual
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float _DepthBiasMeters;
            CBUFFER_END
            struct VertexIn { float3 positionOS : POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; };
            Varyings Vert(VertexIn v)
            {
                Varyings o;
                float3 view = TransformWorldToView(TransformObjectToWorld(v.positionOS));
                float4 clip = TransformWViewToHClip(view);
                // Only shift depth near an occluding surface. Keep the projected centre and size.
                float lift = min(_DepthBiasMeters, max(0.0, -view.z - _ProjectionParams.y - 0.01));
                float4 nearClip = TransformWViewToHClip(view + float3(0,0,lift));
                if(nearClip.w > 0.0001) clip.z = nearClip.z * clip.w / nearClip.w;
                o.positionCS = clip;
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                half value = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).r;
                return half4(i.color.rgb * (value * value * i.color.a * _Intensity), 0);
            }
            ENDHLSL
        }
    }
}
