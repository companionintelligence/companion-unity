Shader "Companion/June strands"
{
    Properties
    {
        _BaseMap ("Strands", 2D) = "white" {}
        _Cutoff ("Cutout", Range(0,1)) = .29
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Pass
        {
            Cull Off
            ZWrite On
            AlphaToMask On
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                half _Cutoff;
            CBUFFER_END

            struct MeshData
            {
                float3 position : POSITION;
                float3 normal : NORMAL;
                float4 strand : TANGENT;
                float2 uv : TEXCOORD0;
                half2 controls : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 diffuse : TEXCOORD1;
                half3 shine : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings Vertex(MeshData v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o=(Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p=TransformObjectToWorld(v.position);
                o.position=TransformWorldToHClip(p);
                o.uv=v.uv;
                float3 n=TransformObjectToWorldNormal(v.normal);
                float3 axis=TransformObjectToWorldDir(v.strand.xyz);
                Light key=GetMainLight();
                float3 view=GetWorldSpaceNormalizeViewDir(p);
                float3 h=SafeNormalize(key.direction+view);
                // Two broad, shifted highlights run across the fibre, never down its length.
                half along=dot(axis,h);
                half root=lerp(.63h,1.04h,smoothstep(.01h,.48h,v.controls.x));
                half tip=smoothstep(.55h,1.h,v.controls.x);
                half shade=.88h + .21h*v.controls.y;
                half direct=saturate(.36h+.64h*dot(n,key.direction));
                half rim=1-saturate(abs(dot(n,view)));
                half broad=exp2(-16.h*(along-.175h)*(along-.175h));
                half fine=exp2(-55.h*(along+.1h)*(along+.1h));
                o.diffuse=(.48h+.62h*key.color*direct)*shade*root*lerp(half3(.86h,.78h,.77h),half3(1.24h,1.04h,.9h),tip);
                o.shine=root*direct*(half3(.062h,.028h,.014h)*broad + half3(.04h,.028h,.024h)*fine);
                o.shine+=half3(.046h,.022h,.012h)*rim*rim;
                return o;
            }
            half4 Fragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half4 silk=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv);
                half coverage=saturate((silk.a-_Cutoff)/max(.04h,fwidth(silk.a))+.5h);
                clip(coverage-.02h);
                return half4(silk.rgb*i.diffuse + i.shine*saturate(silk.r*5.h+.23h), coverage);
            }
            ENDHLSL
        }
    }
}
