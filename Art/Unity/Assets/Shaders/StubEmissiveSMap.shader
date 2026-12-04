// Stand-in for the game's "p0/Reflective/Bumped Emissive Specular SMap" (LEDs, screens, the lamp bulb).
Shader "BR/Stub/Bumped Emissive Specular SMap"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,1)
        _SpecMap ("GlossMap", 2D) = "white" {}
        _SpecColor ("Specular Color", Color) = (1,1,1,1)
        _Glossness ("Specularness", Float) = 1
        _Specularness ("Glossness", Float) = 1
        _ReflectColor ("Reflection Color", Color) = (0.118,0.118,0.118,0.5)
        _MainTex ("Base (RGB) Specular (A)", 2D) = "white" {}
        _Cube ("Reflection Cubemap", Cube) = "" {}
        _BumpMap ("Normalmap", 2D) = "bump" {}
        _EmissionMap ("EmissionMap", 2D) = "white" {}
        _EmissiveColor ("EmissiveColor", Color) = (1,1,1,1)
        _EmissionVisibility ("EmissionVisibility", Float) = 1
        _EmissionPower ("EmissionPower", Float) = 1
        _SpecVals ("Specular Vals", Vector) = (1.1,2,0,0)
        _DefVals ("Defuse Vals", Vector) = (1,0.4,0,0)
        _BumpTiling ("_BumpTiling", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface surf BlinnPhong
        sampler2D _MainTex;
        fixed4 _Color;
        fixed4 _EmissiveColor;
        float _EmissionPower;
        float _EmissionVisibility;
        struct Input { float2 uv_MainTex; };
        void surf (Input IN, inout SurfaceOutput o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Gloss = c.a;
            o.Specular = 0.5;
            o.Emission = _EmissiveColor.rgb * _EmissionPower * _EmissionVisibility;
        }
        ENDCG
    }
}
