Shader "Hovl/Particles/BlendDistort"
{
	Properties
	{
		_MainTex("MainTex", 2D) = "white" {}
		_Noise("Noise", 2D) = "white" {}
		_Flow("Flow", 2D) = "white" {}
		_Mask("Mask", 2D) = "white" {}
		_NormalMap("NormalMap", 2D) = "bump" {}
		_Color("Color", Color) = (0.5,0.5,0.5,1)
		_Distortionpower("Distortion power", Float) = 0
		_SpeedMainTexUVNoiseZW("Speed MainTex U/V + Noise Z/W", Vector) = (0,0,0,0)
		_DistortionSpeedXYPowerZ("Distortion Speed XY Power Z", Vector) = (0,0,0,0)
		_Emission("Emission", Float) = 2
		_Opacity("Opacity", Range( 0 , 3)) = 1
		[Toggle]_Usedepth("Use depth?", Float) = 1
		[Toggle]_Softedges("Soft edges", Float) = 0
		_Depthpower("Depth power", Float) = 1
		[HideInInspector] _texcoord( "", 2D ) = "white" {}
	}

	SubShader
	{
		Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
		Blend SrcAlpha OneMinusSrcAlpha
		Cull Off
		ZWrite Off

		Pass
		{
			HLSLPROGRAM
			#pragma vertex Vert
			#pragma fragment Frag
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

			TEXTURE2D(_MainTex);   SAMPLER(sampler_MainTex);
			TEXTURE2D(_Noise);     SAMPLER(sampler_Noise);
			TEXTURE2D(_Flow);      SAMPLER(sampler_Flow);
			TEXTURE2D(_Mask);      SAMPLER(sampler_Mask);
			TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

			CBUFFER_START(UnityPerMaterial)
				float4 _Color;
				float _Distortionpower;
				float4 _SpeedMainTexUVNoiseZW;
				float4 _DistortionSpeedXYPowerZ;
				float _Emission;
				float _Opacity;
				float _Usedepth;
				float _Depthpower;
			CBUFFER_END

			struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
			struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; float4 screenPos : TEXCOORD1; };

			Varyings Vert(Attributes IN)
			{
				Varyings OUT;
				OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
				OUT.uv = IN.uv;
				OUT.color = IN.color;
				OUT.screenPos = ComputeScreenPos(OUT.positionCS);
				return OUT;
			}

			half4 Frag(Varyings IN) : SV_Target
			{
				float2 mainUV = IN.uv + _Time.y * _SpeedMainTexUVNoiseZW.xy;
				float2 flowUV = IN.uv + _Time.y * _DistortionSpeedXYPowerZ.xy;
				half flow = SAMPLE_TEXTURE2D(_Flow, sampler_Flow, flowUV).r;
				mainUV -= flow * _DistortionSpeedXYPowerZ.z;

				half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, mainUV);
				half mask = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, IN.uv).a;
				half4 n = SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, IN.uv);

				float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
				float2 offset = (n.rg * 2.0 - 1.0) * _Distortionpower * c.a;
				half3 scene = SampleSceneColor(screenUV + offset).rgb;

				half3 rgb = scene * (1.0 - c.a) + c.rgb * _Color.rgb * _Emission * IN.color.rgb * c.a;
				half a = c.a * _Opacity * mask * IN.color.a;

				if (_Usedepth > 0.5)
				{
					float sceneZ = LinearEyeDepth(SampleSceneDepth(IN.screenPos.xy / IN.screenPos.w), _ZBufferParams);
					a *= saturate(_Depthpower * (sceneZ - IN.screenPos.w));
				}
				return half4(rgb, a);
			}
			ENDHLSL
		}
	}
}
