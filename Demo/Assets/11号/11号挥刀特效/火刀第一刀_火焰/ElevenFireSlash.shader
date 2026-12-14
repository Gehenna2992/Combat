Shader "Combat/Eleven Fire Slash"
{
    Properties
    {
        [HDR] _Edge ("Hot Edge", Color) = (1.8, 0.82, 0.21, 1)
        [HDR] _Fire ("Fire", Color) = (1.32, 0.22, 0.018, 1)
        [HDR] _Fringe ("Red Fringe", Color) = (0.83, 0.045, 0.005, 1)
        _Brightness ("Brightness", Range(0, 3)) = 1
        [HideInInspector] _SweepOpacity ("Sweep Opacity", Range(0, 1)) = 1
        [Toggle(_EMBER_PARTICLE)] _EmberParticle ("Ember Particle", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+5" "RenderType" = "Transparent" }
        Pass
        {
            Name "Fire Slash"
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local _EMBER_PARTICLE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Edge;
                half4 _Fire;
                half4 _Fringe;
                half _Brightness;
                half _SweepOpacity;
                float _EmberParticle;
            CBUFFER_END

            struct Attributes
            {
                float3 position : POSITION;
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
                output.position = TransformObjectToHClip(input.position);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            float Hash(float value)
            {
                return frac(sin(value * 57.27 + 21.51) * 43758.54);
            }

            float2 FlameShapes(float along, float height, float density, float scale, float seed)
            {
                // Higher points bend back along the sweep. Only adjacent flame shapes can overlap.
                float cell = along * density + height * height * 1.30;
                float2 flames = 0;
                [unroll]
                for (int offset = -1; offset <= 1; ++offset)
                {
                    float index = floor(cell) + offset;
                    float ySeed = Hash(index + seed);
                    float xSeed = Hash(index + seed + 44.3);
                    float phase = Hash(index + seed + 86.4) * TWO_PI;
                    float length = scale * lerp(.26, 1.02, pow(ySeed, .70));
                    float rise = saturate(height / length);
                    float center = index + lerp(.19, .81, xSeed);
                    center += sin(rise * 5.4 + phase) * (.12 + .12 * rise);
                    float taper = lerp(.39, .023, pow(rise, .62)) * lerp(.8, 1.25, xSeed);
                    float distance = abs(cell - center) / taper;
                    float tip = 1.0 - smoothstep(.84, 1.0, rise);
                    float outline = (1.0 - smoothstep(.72, 1.08, distance)) * tip;
                    float centerLight = (1.0 - smoothstep(.22, .75, distance)) * tip;
                    flames = max(flames, float2(outline, centerLight));
                }
                return flames;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                #if defined(_EMBER_PARTICLE)
                    float2 uv = input.uv * 2.0 - 1.0;
                    float taper = saturate(1.0 - abs(uv.y));
                    float distance = abs(uv.x + .18 * uv.y * uv.y) / max(.045, .61 * taper);
                    float outer = (1.0 - smoothstep(.35, 1.0, distance)) * taper;
                    float core = (1.0 - smoothstep(.08, .58, distance)) * taper * taper;
                    half alpha = outer * input.color.a;
                    half3 emission = (_Fire.rgb * outer + _Edge.rgb * core) * input.color.a * _Brightness;
                    return half4(emission * lerp(half3(1, 1, 1), input.color.rgb, .42), alpha * .5);
                #else
                    float u = input.uv.x;
                    float v = input.uv.y;
                    float along = u + .010 * sin(v * 29.0 + u * 14.0);
                    float root = .855 + .006 * sin(u * 31.0) + .005 * sin(u * 87.0);
                    float rise = max(0.0, (v - root) / (1.0 - root));
                    float envelope = smoothstep(.04, .44, u) * (1.0 - smoothstep(.88, 1.0, u));
                    float2 tongues = FlameShapes(along, rise, 10.5, 1.0, 17.7);
                    float2 wisps = FlameShapes(along + .022, rise, 18.0, .70, 117.5);
                    float outside = smoothstep(root - .019, root + .012, v);
                    float outer = max(tongues.x, wisps.x * .67) * outside;
                    float hot = max(tongues.y, wisps.y * .48) * outside * (1.0 - smoothstep(.18, .82, rise));

                    float edgeDistance = abs(v - root);
                    float rim = 1.0 - smoothstep(.006, .024, edgeDistance);
                    float corona = 1.0 - smoothstep(.014, .119, edgeDistance);
                    float crease = .735 + sin(u * 23.0 + .8) * .025;
                    float filament = (1.0 - smoothstep(.004, .022, abs(v - crease)))
                        * smoothstep(.38, .85, sin(u * 40.0) * .5 + .5);
                    float fray = (1.0 - smoothstep(.46, .76, rise)) * (1.0 - smoothstep(.0, .13, edgeDistance));
                    half3 emission = _Fringe.rgb * (corona * .34 + outer * .64 + fray * .15)
                        + _Fire.rgb * (rim * .63 + hot * .82 + filament * .27)
                        + _Edge.rgb * (rim * .88 + hot * .38);
                    half coverage = saturate(rim * .64 + outer * .61 + corona * .15);
                    envelope *= _SweepOpacity;
                    return half4(emission * _Brightness * envelope, coverage * envelope);
                #endif
            }
            ENDHLSL
        }
    }
}