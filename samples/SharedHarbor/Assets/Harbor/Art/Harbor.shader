// 頂点カラーのミニチュア。海の明るさだけをカメラの上下に合わせて変える。
Shader "SharedHarbor/Harbor"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct Varyings
            {
                float4 position : SV_POSITION;
                half4 tint : COLOR;
                float4 projected : TEXCOORD0;
            };

            Varyings vert(float4 position : POSITION, float4 color : COLOR)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(position);
                o.tint = color;
                o.projected = ComputeScreenPos(o.position);
                return o;
            }

            fixed4 frag(Varyings i) : SV_Target
            {
                half3 color = i.tint.rgb;
                if (i.tint.a < .99)
                {
                    float y = i.projected.y / i.projected.w;
                    half3 sea = lerp(half3(.075, .38, .49), half3(.13, .64, .68), 1 - smoothstep(.3, 1, y));
                    sea *= .78 + .22 * smoothstep(0, .28, y);
                    float ripple = (1 - smoothstep(.75, .86, y)) * smoothstep(.025, .21, y);
                    color = i.tint.a < .1 ? sea : lerp(sea, color, ripple);
                }
                #ifndef UNITY_COLORSPACE_GAMMA
                color = GammaToLinearSpace(color);
                #endif
                return half4(color, 1);
            }
            ENDCG
        }
    }
}
