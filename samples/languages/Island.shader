// Unity ShaderLab
Shader "Demo/Island"
{
    Properties
    {
        _Color ("Color", Color) = (0.48, 0.58, 1, 1)
        _MainTex ("Texture", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 _Color;
            fixed4 frag () : SV_Target { return _Color; }
            ENDCG
        }
    }
}
