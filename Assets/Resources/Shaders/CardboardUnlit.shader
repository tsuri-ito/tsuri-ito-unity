// 段ボール工作用のシンプルな Unlit シェーダー（アルファで切り抜き + フェード）。
// Resources に置いているのでビルドにも必ず含まれる（Shader.Find で取得）。
Shader "TsuriIto/CardboardUnlit"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Range(0,1)) = 0.5
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1   // 半透明（光の筋・泡・エフェクト）は Off
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZWrite [_ZWrite]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            float _Cutoff;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float fog : TEXCOORD1; };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                // 水中っぽく、遠いほど青く霞ませる
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.fog = saturate((length(wp - _WorldSpaceCameraPos) - 10.0) / 40.0);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                clip(c.a - _Cutoff);
                c.rgb *= _Color.rgb;
                c.rgb = lerp(c.rgb, fixed3(0.16, 0.38, 0.58), i.fog * 0.55);
                c.a *= _Color.a;   // テクスチャのアルファ（光の筋・泡のうすい部分）× フェード
                return c;
            }
            ENDCG
        }
    }
}
