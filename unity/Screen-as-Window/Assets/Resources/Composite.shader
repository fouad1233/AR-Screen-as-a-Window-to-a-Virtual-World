// Compositing (project stage 6): camera frame with the monitor area replaced by the rendered window.
// _MainTex = camera frame (rows uploaded top row first, so image row = (1 - v) * height).
// _H = homography camera pixel -> window UV (3x3 in the top-left of a 4x4), from Compositor.cs.
// _WinTex = Eye Camera's off-axis render of the window, UV (0,0) bottom-left .. (1,1) top-right.
Shader "Hidden/Composite"
{
    Properties { _MainTex ("Camera", 2D) = "white" {} _WinTex ("Window", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex, _WinTex;
            float4x4 _H;
            float4 _CamSize;  // camera width, height (px)
            float _Feather;   // soft edge width in window UV
            float _Valid;     // 0 = no recent pose: camera frame only

            fixed4 frag(v2f_img i) : SV_Target
            {
                float2 camUv = float2(i.uv.x, 1 - i.uv.y);
                fixed4 c = tex2D(_MainTex, camUv);
                float3 p = mul((float3x3)_H, float3(camUv * _CamSize.xy, 1));
                float2 w = p.xy / p.z;
                float2 edge = min(w, 1 - w) + _Feather;  // soft edge lies on the black frame, so the real screen never shows through
                float a = _Valid * step(0, p.z) * saturate(min(edge.x, edge.y) / _Feather);
                return lerp(c, tex2D(_WinTex, w), a);
            }
            ENDCG
        }
    }
}
