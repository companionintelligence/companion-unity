Shader "Hidden/Compass/HdriCamera"
{
    Properties
    {
        _MainTex ("Equirectangular world", 2D) = "white" {}
        _Heading ("Bearing", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off Fog { Mode Off }
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Heading;
            struct outv { float4 vertex:SV_POSITION; float3 view:TEXCOORD0; };

            outv vert(float4 vertex:POSITION)
            {
                outv o;
                o.vertex = UnityObjectToClipPos(vertex);
                o.view = vertex.xyz;
                return o;
            }

            fixed4 frag(outv i):SV_Target
            {
                // Project one view ray per pixel. The source stores the south pole first.
                float3 d = normalize(i.view);
                float2 uv = float2(
                    0.5 + (atan2(d.x,d.z) + _Heading*UNITY_PI/180.0) / (2.0*UNITY_PI),
                    0.5 + asin(clamp(d.y,-1,1)) / UNITY_PI);
                return fixed4(tex2Dlod(_MainTex,float4(uv,0,0)).rgb,1);
            }
            ENDCG
        }
    }
}
