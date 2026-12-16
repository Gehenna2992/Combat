Shader "CombatFX/SunsetArc"
{
    Properties
    {
        [HDR] _Pearl ("亮边", Color) = (1,.975,.91,1)
        [HDR] _Honey ("前端", Color) = (1,.50,.115,1)
        [HDR] _Twilight ("尾端", Color) = (.42,.22,.99,1)
        [HDR] _Cyan ("内弧", Color) = (.18,.77,1,1)
        _Intensity ("亮度", Range(0,4)) = 1.2
        _SweepOpacity ("不透明度", Range(0,1)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+8" "IgnoreProjector"="True" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off ZWrite Off ZTest LEqual
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Pearl, _Honey, _Twilight, _Cyan;
                half _Intensity, _SweepOpacity;
            CBUFFER_END

            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings Vert(float4 vertex : POSITION, float2 uv : TEXCOORD0)
            {
                Varyings o;
                o.position = TransformObjectToHClip(vertex.xyz);
                o.uv = uv;
                return o;
            }

            // Preserve subpixel filaments on shallow views.
            float Ribbon(float d, float radius)
            {
                float aa = max(.0015, .55 * fwidth(d));
                return saturate((radius + aa - abs(d)) / (2 * aa)) * saturate(radius / aa);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float u = i.uv.x;
                float v = i.uv.y;
                // CombatBladeSweep places the outer sample at v=.86, then adds a soft fringe.
                float span = smoothstep(.0, .63, u);
                float tip = .86 - .018 * span;
                float rise = smoothstep(.01, .52, u);
                float inner = .74 - .60 * span + .055 * sin(6.8*u);
                float nose = saturate((.858 - v) * 1.35);
                float cutoff = 1 - .24 * nose * nose;
                float frontFade = 1 - smoothstep(cutoff - .092, cutoff, u);
                float taper = smoothstep(.0, .34, u) * frontFade;
                float halo = exp2(-16 * abs(v - tip)) * (1 - smoothstep(.87, .995, v));
                float rim = Ribbon(v - tip, (.006 + .033 * rise) * (1 - smoothstep(.836,.999,u)));
                float glow = smoothstep(inner - .10, inner + .17, v) * (1 - smoothstep(.79,.91,v));
                float stroke = Ribbon(v - inner, .005 + .012 * rise)
                             * smoothstep(.14,.48,u) * (1 - smoothstep(.58,.79,u));
                float band = (v - inner) / max(.11, .86 - inner);
                float echo = Ribbon(band - .36 - .16 * u, .017) * smoothstep(.25,.52,u) * (1 - smoothstep(.60,.77,u));
                float glint = Ribbon(v - (.76 - .11*u*u), .005 + .005 * rise)
                            * smoothstep(.38,.67,u) * (1 - smoothstep(.81,.96,u));
                float split = Ribbon(v - (.68 - .44 * u),.008) * smoothstep(.05,.31,u) * (1 - smoothstep(.39,.58,u));
                half3 hue = lerp(_Twilight.rgb, _Honey.rgb, smoothstep(.34,.90,u + v*.08));
                half3 pearl = lerp(_Cyan.rgb, _Pearl.rgb, smoothstep(.23,.8,u));
                half3 body = lerp(_Twilight.rgb, hue, smoothstep(.18,.83,band));
                float energy = .21 + .31 * saturate(band*band) + .055 * sin(band*17 + u*3);
                half3 light = body * (glow * energy) + hue * halo * .92
                            + pearl * (rim * 1.4 + glint * .85) + _Cyan.rgb * (.52 * stroke + .39 * split)
                            + _Honey.rgb * echo * .38;
                float coverage = saturate(glow * .43 + rim + halo * .48 + (glint + stroke + echo + split) * .44);
                float opacity = taper * _SweepOpacity;
                return half4(light * opacity * _Intensity, coverage * opacity * saturate(_Intensity));
            }
            ENDHLSL
        }
    }
}
