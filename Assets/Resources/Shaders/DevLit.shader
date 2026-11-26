// デベロッパーツールの銃モデル用。ライトに頼らない簡単な陰影（ビルドで消えないよう Resources に置く）
Shader "TsuriIto/DevLit"
{
    Properties { _Color ("Color", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            fixed4 _Color;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.n = UnityObjectToWorldNormal(v.normal);
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 n = normalize(i.n);
                float d = saturate(dot(n, normalize(float3(-0.4, 0.8, -0.5))));
                float rim = pow(1 - saturate(dot(n, float3(0, 0, -1))), 3) * 0.25;
                return fixed4(_Color.rgb * (0.35 + 0.75 * d) + rim, 1);
            }
            ENDCG
        }
    }
}
