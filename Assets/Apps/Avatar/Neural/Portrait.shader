Shader "Companion/Avatar/Portrait"
{
    Properties
    {
        [HideInInspector] _Expression ("Portrait expression", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Expression;
            CBUFFER_END

            struct Input
            {
                float3 center : POSITION;
                half4 paint : COLOR;
                float2 corner : TEXCOORD0;
                float3 axis0 : TEXCOORD1;
                float3 axis1 : TEXCOORD2;
                float3 axis2 : TEXCOORD3;
                float3 jaw : TEXCOORD4;
                float3 blink : TEXCOORD5;
                float3 smile : TEXCOORD6;
                float3 press : TEXCOORD7;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 positionCS : SV_POSITION;
                half4 paint : COLOR;
                half2 delta : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Output vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Output o;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 local = v.center + v.jaw*_Expression.x + v.blink*_Expression.y
                                       + v.smile*_Expression.z + v.press*_Expression.w;
                float3 p = mul(UNITY_MATRIX_MV, float4(local, 1)).xyz;
                float4 pos = mul(UNITY_MATRIX_P, float4(p, 1));
                // Project the three one-sigma axes independently in each eye.
                float3 a = mul((float3x3)UNITY_MATRIX_MV, v.axis0);
                float3 b = mul((float3x3)UNITY_MATRIX_MV, v.axis1);
                float3 c = mul((float3x3)UNITY_MATRIX_MV, v.axis2);
                float inv = rcp(max(.05, pos.w));
                float2 scale = .5 * _ScaledScreenParams.xy * inv * float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
                float3 depth = float3(a.z,b.z,c.z) * inv;
                float3 u = (float3(a.x,b.x,c.x) + p.x * depth) * scale.x;
                float3 w = (float3(a.y,b.y,c.y) + p.y * depth) * scale.y;
                // Cholesky factor of the projected covariance. The diagonal floor
                // keeps subpixel points continuous as the viewer walks away.
                float xx = sqrt(dot(u,u) + .3);
                float xy = dot(u,w) / xx;
                float yy = sqrt(max(.3, dot(w,w) + .3 - xy*xy));
                float2 pixels = float2(xx*v.corner.x, xy*v.corner.x + yy*v.corner.y);
                pos.xy += pixels * (2 * pos.w) / _ScaledScreenParams.xy;
                o.positionCS = pos;
                o.delta = v.corner;
                o.paint = v.paint;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                    o.paint.rgb = SRGBToLinear(o.paint.rgb);
                #endif
                return o;
            }
            half4 frag(Output i) : SV_Target
            {
                half r2 = dot(i.delta,i.delta);
                clip(9.0h - r2);
                return half4(i.paint.rgb, i.paint.a * exp(-.5h*r2));
            }
            ENDHLSL
        }
    }
}
