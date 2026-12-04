// Stand-in for the game's "p0/Reflective/Bumped Specular SMap" (the game's shaders can't go into our bundle).
// Same property names, so the values we set here carry over when the client swaps in the game's shader.
// The simple lighting below is only for the Unity editor.
Shader "BR/Stub/Bumped Specular SMap"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,1)
        _MainTex ("Base (RGB) Specular (A)", 2D) = "white" {}
        _SpecMap ("GlossMap", 2D) = "white" {}
        _SpecColor ("Specular Color", Color) = (1,1,1,1)
        _Glossness ("Specularness", Float) = 1
        _Specularness ("Glossness", Float) = 1
        _ReflectColor ("Reflection Color", Color) = (0.118,0.118,0.118,0.5)
        _Cube ("Reflection Cubemap", Cube) = "" {}
        _BumpMap ("Normalmap", 2D) = "bump" {}
        _SpecVals ("Specular Vals", Vector) = (1.1,2,0,0)
        _DefVals ("Defuse Vals", Vector) = (1,0.4,0,0)
        _BumpTiling ("_BumpTiling", Float) = 1
        _NormalIntensity ("Normal intensity", Float) = 1
        _NormalUVMultiplier ("Normal UV tiling", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface surf BlinnPhong
        sampler2D _MainTex;
        sampler2D _BumpMap;
        fixed4 _Color;
        struct Input { float2 uv_MainTex; };
        void surf (Input IN, inout SurfaceOutput o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Gloss = c.a;
            o.Specular = 0.5;
            o.Normal = UnpackNormal(tex2D(_BumpMap, IN.uv_MainTex));
        }
        ENDCG
    }
}
