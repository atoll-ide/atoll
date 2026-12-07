// HLSL: vertex shader
cbuffer Constants : register(b0)
{
    float4x4 WorldViewProj;
    float Time;
};

struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

VSOut main(float3 position : POSITION, float2 uv : TEXCOORD0)
{
    VSOut o;
    o.pos = mul(float4(position, 1.0f), WorldViewProj);
    o.uv = uv + sin(Time * 0.5f);
    return o;
}
