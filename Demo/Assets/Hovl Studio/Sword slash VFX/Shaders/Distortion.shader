Shader "Hovl/Particles/Distortion"
{
	Properties
	{
		_NormalMap("Normal Map", 2D) = "bump" {}
		_Distortionpower("Distortion power", Float) = 0.05
		_InvFade ("Soft Particles Factor", Range(0.01,3.0)) = 1.0
	}

	SubShader
	{
		Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" }
		Blend SrcAlpha OneMinusSrcAlpha
		Cull Off
		ZWrite Off

		Pass
		{
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

			TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

			CBUFFER_START(UnityPerMaterial)
				float _Distortionpower;
				float _InvFade;
			CBUFFER_END

			struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
			struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

			Varyings Vert(Attributes IN)
			{
				Varyings OUT;
				OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
				OUT.uv = IN.uv;
				OUT.color = IN.color;
				return OUT;
			}

			half4 Frag(Varyings IN) : SV_Target
			{
				float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
				half4 n = SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, IN.uv);
				half2 distortion = (n.rg * 2.0 - 1.0) * _Distortionpower;
				half3 scene = SampleSceneColor(screenUV + distortion).rgb;
				half strength = saturate((abs(n.r) + abs(n.g)) * 30.0 - 0.03);
				return half4(scene, strength * IN.color.a);
			}
			ENDHLSL
		}
	}
}
