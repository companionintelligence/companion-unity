// One slice of the environment depth texture array, copied into a float render texture so the CPU can read it back
// (Companion.Capture.EnvironmentDepthCapture). Unity does not know the format of the runtime's own depth texture on a
// Quest (its graphicsFormat is None), so it can be neither read back nor copied directly, only sampled, as AR
// Foundation's occlusion shaders sample it: here with the same uv convention, point sampled, value unchanged.
Shader "Hidden/Companion/EnvironmentDepthSlice"
{
    SubShader
    {
        ZTest Always Cull Off ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma require 2darray
            #include "UnityCG.cginc"

            UNITY_DECLARE_TEX2DARRAY_NOSAMPLER(_DepthArray);
            SamplerState point_clamp_sampler;
            float _Slice;

            float4 frag (v2f_img i) : SV_Target
            {
                float depth = _DepthArray.Sample(point_clamp_sampler, float3(i.uv, _Slice)).r;
                return float4(depth, 0, 0, 1);
            }
            ENDCG
        }
    }
}
