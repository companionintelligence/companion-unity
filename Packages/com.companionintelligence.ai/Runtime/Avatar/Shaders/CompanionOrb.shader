// The Green Orb (OrbAvatar): a port of companion-avatar's orbShaders.ts. One shader draws all four parts, chosen by
// _Part: 0 the ball, 1 the halo, 2 the rings, 3 the motes. Premultiplied "over" blending, so the light adds to a dark
// backdrop (or passthrough) and the ball still reads against a light one. Single-pass instanced stereo safe: the halo,
// rings and motes face each eye's view, and the ball traces its ray from each eye's camera position.
Shader "Companion/Orb"
{
    Properties
    {
        _Part ("Part (0 ball, 1 halo, 2 rings, 3 motes)", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        _Deep ("Deep", Color) = (0.0392, 0.3882, 0.3451, 1)
        _Mid ("Mid", Color) = (0.0706, 0.6392, 0.4784, 1)
        _Bright ("Bright", Color) = (0.2392, 0.9490, 0.6510, 1)
        _Hot ("Hot", Color) = (0.8627, 1, 0.9412, 1)
        _Flow ("Flow phase", Float) = 0
        _Orbit ("Orbit phase", Float) = 0
        _Churn ("Filament brightness", Float) = 0.35
        _Glow ("Glow", Float) = 0.8
        _Voice ("Voice", Float) = 0
        _Sparkle ("Sparkle", Float) = 0
        _Opacity ("Opacity", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Orb"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Part;
                float _Cull;
                half4 _Deep;
                half4 _Mid;
                half4 _Bright;
                half4 _Hot;
                float _Flow;
                float _Orbit;
                float _Churn;
                float _Glow;
                float _Voice;
                float _Sparkle;
                float _Opacity;
            CBUFFER_END

            // x: age 0..1, y: strength (0 = no ring). Set with Material.SetVectorArray.
            float4 _Rings[6];

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 seed : TEXCOORD1; // motes: phase, speed, radius, tilt (0..1)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 objectPos : TEXCOORD0;
                float3 cameraObj : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float light : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float OrbHash(float3 p)
            {
                return frac(sin(dot(p, float3(127.1, 311.7, 74.7))) * 43758.5453123);
            }

            float3 OrbGradient(float3 cell)
            {
                float3 g = float3(OrbHash(cell), OrbHash(cell + float3(17.0, 59.4, 15.0)), OrbHash(cell + float3(-41.0, 23.2, 87.6)));
                return normalize(g * 2.0 - 1.0 + 1e-4);
            }

            // Gradient noise, roughly -1..1.
            float OrbNoise(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                float3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                float n000 = dot(OrbGradient(i), f);
                float n100 = dot(OrbGradient(i + float3(1, 0, 0)), f - float3(1, 0, 0));
                float n010 = dot(OrbGradient(i + float3(0, 1, 0)), f - float3(0, 1, 0));
                float n110 = dot(OrbGradient(i + float3(1, 1, 0)), f - float3(1, 1, 0));
                float n001 = dot(OrbGradient(i + float3(0, 0, 1)), f - float3(0, 0, 1));
                float n101 = dot(OrbGradient(i + float3(1, 0, 1)), f - float3(1, 0, 1));
                float n011 = dot(OrbGradient(i + float3(0, 1, 1)), f - float3(0, 1, 1));
                float n111 = dot(OrbGradient(i + float3(1, 1, 1)), f - float3(1, 1, 1));
                return 1.4 * lerp(
                    lerp(lerp(n000, n100, u.x), lerp(n010, n110, u.x), u.y),
                    lerp(lerp(n001, n101, u.x), lerp(n011, n111, u.x), u.y),
                    u.z);
            }

            float3 OrbTwist(float3 p, float angle)
            {
                float c = cos(angle);
                float s = sin(angle);
                return float3(c * p.x + s * p.z, p.y, -s * p.x + c * p.z);
            }

            float3 OrbSpin(float3 v, float3 axis, float angle)
            {
                float c = cos(angle);
                float s = sin(angle);
                return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
            }

            float ObjectScale()
            {
                float4x4 m = GetObjectToWorldMatrix();
                return length(float3(m._m00, m._m10, m._m20));
            }

            // A quad drawn in view space around a point given in object space, facing each eye.
            float4 Billboard(float3 centreOS, float2 corner, float size)
            {
                float3 centreVS = TransformWorldToView(TransformObjectToWorld(centreOS));
                centreVS.xy += corner * size;
                return TransformWViewToHClip(centreVS);
            }

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.uv = v.uv;
                if (_Part < 0.5)
                {
                    o.objectPos = v.positionOS.xyz;
                    o.cameraObj = TransformWorldToObject(GetCameraPositionWS());
                    o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                }
                else if (_Part < 2.5)
                {
                    o.positionCS = Billboard(float3(0, 0, 0), v.positionOS.xy, ObjectScale());
                }
                else
                {
                    float tilt = v.seed.w * 6.2831853;
                    float3 axis = normalize(float3(sin(tilt) * 0.6, 1.0, cos(tilt) * 0.6));
                    float3 p = OrbSpin(normalize(v.positionOS.xyz), axis, _Orbit * (0.35 + v.seed.y) + v.seed.x * 6.2831853);
                    float r = lerp(1.2, 2.2, v.seed.z) * (1.0 + 0.1 * sin(_Flow * 2.0 + v.seed.x * 31.0) + 0.3 * _Voice);
                    float size = ObjectScale() * (0.05 + 0.05 * v.seed.z);
                    o.positionCS = Billboard(p * r, v.uv - 0.5, size);
                    float twinkle = 0.5 + 0.5 * sin(_Flow * (3.0 + 4.0 * v.seed.y) + v.seed.x * 47.0);
                    o.light = twinkle * (1.0 - smoothstep(1.6, 2.4, r));
                }
                return o;
            }

            half4 Ball(Varyings i)
            {
                // Drawn on its back faces (Cull Front), so it still draws with the camera inside it.
                float3 ro = i.cameraObj;
                float3 rd = normalize(i.objectPos - ro);
                float b = dot(ro, rd);
                float c = dot(ro, ro) - 1.0;
                float disc = b * b - c;
                clip(disc - 1e-6);
                float root = sqrt(disc);
                float tNear = max(-b - root, 0.0);
                float tFar = -b + root;
                clip(tFar - 1e-6);

                float edge = sqrt(saturate(dot(ro, ro) - b * b));
                float fresnel = edge * edge * edge;
                float3 shell = lerp(_Deep.rgb * 0.55, _Mid.rgb * 1.1, fresnel) + _Bright.rgb * pow(edge, 10.0) * 0.6;
                float shellAlpha = 0.3 + 0.5 * fresnel;

                float coreSize = 0.24 + 0.08 * _Voice;
                float core = exp(-(edge * edge) / (coreSize * coreSize));
                float3 coreLight = lerp(_Bright.rgb, _Hot.rgb, 0.45 + 0.3 * _Voice) * core * (0.5 + 0.9 * _Voice);

                float filaments = 0.0;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    float s = (k + 0.5) / 3.0;
                    float3 p = ro + rd * lerp(tNear, tFar, s);
                    float r = length(p);
                    float3 dir = OrbTwist(p / max(r, 1e-3), _Flow * 0.3);
                    float3 q = dir * 2.3 + float3(0.0, r * 0.9 - _Flow * 0.45, r * 0.5);
                    q += 0.35 * OrbNoise(q * 0.8 + float3(_Flow * 0.17, -_Flow * 0.11, 0.0));
                    float ridge = saturate(1.0 - abs(OrbNoise(q)));
                    float strand = pow(ridge, 14.0) + 0.18 * pow(ridge, 4.0);
                    filaments += strand * smoothstep(1.0, 0.2, r);
                }
                filaments /= 3.0;
                float3 filamentLight = lerp(_Bright.rgb, _Hot.rgb, 0.25 + 0.4 * _Sparkle) * filaments * (0.9 + 1.6 * _Churn);

                float3 colour = (shell + coreLight + filamentLight) * _Glow;
                float alpha = saturate(shellAlpha + 0.6 * core + 0.4 * filaments);
                return half4(colour * _Opacity, alpha * _Opacity);
            }

            half4 Halo(float2 uv)
            {
                float d = length(uv - 0.5) * 2.0;
                clip(1.0 - d);
                float inner = exp(-d * d * 9.0);
                float outer = exp(-d * d * 3.0) * (1.0 - d);
                float3 colour = (_Bright.rgb * inner * 0.7 + _Mid.rgb * outer * 0.45 + _Deep.rgb * outer * 0.25) * _Glow;
                float alpha = (inner * 0.3 + outer * 0.1) * min(_Glow, 1.5);
                return half4(colour * _Opacity, alpha * _Opacity);
            }

            half4 RingsLight(float2 uv)
            {
                float d = length(uv - 0.5) * 2.0;
                clip(1.0 - d);
                float light = 0.0;
                [unroll] for (int k = 0; k < 6; k++)
                {
                    float4 ring = _Rings[k];
                    if (ring.y <= 0.0) continue;
                    float age = ring.x;
                    float left = saturate(1.0 - age);
                    float radius = lerp(0.33, 0.97, 1.0 - pow(left, 2.2));
                    float width = lerp(0.035, 0.01, age);
                    float x = (d - radius) / width;
                    light += 0.6 * exp(-x * x) * pow(left, 1.5) * ring.y;
                }
                float3 colour = lerp(_Bright.rgb, _Hot.rgb, 0.2) * light;
                return half4(colour * _Opacity, saturate(light * 0.25) * _Opacity);
            }

            half4 Mote(float2 uv, float twinkle)
            {
                float d = length(uv - 0.5) * 2.0;
                clip(1.0 - d);
                float a = (1.0 - d) * (1.0 - d) * twinkle;
                float3 colour = lerp(_Bright.rgb, _Hot.rgb, 0.3 + 0.5 * _Sparkle) * a * (0.6 + 0.6 * _Glow);
                return half4(colour * _Opacity, a * 0.3 * _Opacity);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                if (_Part < 0.5) return Ball(i);
                if (_Part < 1.5) return Halo(i.uv);
                if (_Part < 2.5) return RingsLight(i.uv);
                return Mote(i.uv, i.light);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
