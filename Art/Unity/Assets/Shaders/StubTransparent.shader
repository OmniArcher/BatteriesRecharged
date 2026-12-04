// Stand-in for the game's "p0/Transparent/Reflective/Specular" (the clear blister plastic).
Shader "BR/Stub/Transparent Reflective Specular"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,0.15)
        _SpecColor ("Specular Color", Color) = (1,1,1,1)
        _ReflectColor ("Reflection Color", Color) = (0.5,0.5,0.5,0.5)
        _MainTex ("Base (RGB) Gloss (A)", 2D) = "white" {}
        _SpecTex ("Specular (R)", 2D) = "white" {}
        _Cube ("Reflection Cubemap", Cube) = "" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        CGPROGRAM
        #pragma surface surf BlinnPhong alpha
        sampler2D _MainTex;
        fixed4 _Color;
        struct Input { float2 uv_MainTex; };
        void surf (Input IN, inout SurfaceOutput o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = _Color.a;
            o.Gloss = 1;
            o.Specular = 0.8;
        }
        ENDCG
    }
}
