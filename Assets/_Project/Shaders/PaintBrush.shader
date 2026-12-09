// 메쉬를 UV 공간에 펼쳐 캔버스 RenderTexture에 그립니다.
// 픽셀마다 보간된 오브젝트 공간 위치로 브러시와의 3D 거리를 재므로 UV 이음새를 넘어도 획이 끊기지 않습니다.
// 색은 SetVector로 선형 값을 받습니다 (Properties 블록이 없어 SetColor의 색 공간 변환에 기대지 않음).
Shader "Hidden/Wonju/PaintBrush"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionOS : TEXCOORD0;
            float3 normalOS : TEXCOORD1;
            float2 uv : TEXCOORD2;
        };

        // UV(0~1)를 렌더 타깃 전체에 대응하는 클립 좌표로 바꿉니다.
        float4 UVToClip(float2 uv)
        {
            float2 p = uv * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
                p.y = -p.y;
            #endif
            return float4(p, 0.0, 1.0);
        }

        Varyings Vert(Attributes input)
        {
            Varyings o;
            o.positionCS = UVToClip(input.uv);
            o.positionOS = input.positionOS.xyz;
            o.normalOS = input.normalOS;
            o.uv = input.uv;
            return o;
        }

        // ── 부위 마스크 (PartFill, 선 안에만 칠하는 붓이 함께 씀) ──
        // 마스크 R = 부위 ID × _MaskValueStep, G = 가장 가까운 다른 채우기 그룹 부위, B = 그 경계까지 표면 거리(2cm = 1).
        // bits = CharacterParts.FillGroupBits: 부위 ID마다 1 << ID (하의처럼 여러 부위를 한 그룹으로).
        TEXTURE2D(_PartMask);
        float4 _PartMask_TexelSize; // PaintCanvas가 넘김 (1/w, 1/h, w, h)
        float _MaskValueStep;       // CharacterParts.MaskValueStep

        bool InGroup(float encoded, float bits)
        {
            float id = round(encoded * 255.0 / _MaskValueStep);
            return id > 0.5 && fmod(floor(bits / exp2(id)), 2.0) > 0.5;
        }

        // 텍셀 하나의 부호 값: 그룹 안이면 +, 밖이면 −. 크기는 경계까지의 거리(B)라 0이 실제 경계선입니다.
        float Signed(int2 texel, float bits)
        {
            texel = clamp(texel, int2(0, 0), int2(_PartMask_TexelSize.zw) - 1);
            float4 m = LOAD_TEXTURE2D(_PartMask, texel);
            bool first = InGroup(m.r, bits);
            bool second = InGroup(m.g, bits);
            if (first == second) return first ? 1.0 : -1.0;
            return first ? m.b : -m.b;
        }

        // B는 2cm = 1. 텍셀 한 칸은 1~3mm(0.05~0.15)라, 이웃끼리 0.3(6mm) 넘게 부호가 엇갈리면 이어진 표면이 아닙니다.
        float Neighbor(float value, float own)
        {
            return (value * own < 0.0 && abs(value - own) > 0.3) ? own : value;
        }

        // uv 픽셀이 그룹에 덮이는 정도(0~1).
        // 부호 값을 쌍선형 보간하면 0이 되는 선이 텍셀 사이를 지나는 매끈한 경계가 됩니다 (마스크 자체는 점 샘플링).
        // 이 픽셀이 속한 텍셀의 값과 이웃 텍셀이 반대 부호인데 값 차이가 몇 텍셀 거리보다 크면, 표면에서 이어진 이웃이
        // 아니라 텍스처에서만 맞닿은 다른 UV 섬이므로(이음새) 자기 값으로 바꿉니다. 안 그러면 이음새를 따라 칠이 반투명해져
        // 밑색이 점선처럼 비칩니다.
        // 캔버스 한 픽셀 폭으로 안티에일리어싱하고, 경계 밖으로 반 픽셀 넘쳐 칠해 이웃 부위를 채운 색과
        // 반투명끼리 만나 밑색(흰색)이 비치는 실선이 생기지 않게 합니다 (나중에 칠한 쪽이 경계를 덮음).
        float GroupCoverage(float2 uv, float bits)
        {
            float2 p = uv * _PartMask_TexelSize.zw - 0.5;
            int2 i = int2(floor(p));
            float2 f = p - floor(p);
            float own = Signed(int2(floor(uv * _PartMask_TexelSize.zw)), bits);
            float s00 = Neighbor(Signed(i, bits), own), s10 = Neighbor(Signed(i + int2(1, 0), bits), own);
            float s01 = Neighbor(Signed(i + int2(0, 1), bits), own), s11 = Neighbor(Signed(i + int2(1, 1), bits), own);
            float s = lerp(lerp(s00, s10, f.x), lerp(s01, s11, f.x), f.y);
            return saturate(s / max(fwidth(s), 1e-4) + 1.0);
        }
        ENDHLSL

        Pass
        {
            Name "Brush"
            // 색만 섞고 알파 채널은 1로 유지합니다.
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 _BrushStart;   // xyz: 획 시작점 (오브젝트 공간)
            float4 _BrushEnd;     // xyz: 획 끝점
            float4 _BrushNormal;  // xyz: 칠하는 면의 법선
            float4 _BrushColor;   // 선형 색
            float _BrushRadius;
            float _BrushHardness; // 0~1, 1이면 가장자리가 딱 떨어짐
            float _EraseMode;     // 1이면 _BrushColor 대신 처음 텍스처의 색으로 되돌림
            float _ClipBits;      // 0이 아니면 이 채우기 그룹 안에만 칠함 (선 안에만 칠하기). 경계는 채우기와 같은 선
            TEXTURE2D(_BaseTex);
            SAMPLER(sampler_BaseTex);

            half4 Frag(Varyings input) : SV_Target
            {
                float3 a = _BrushStart.xyz;
                float3 ab = _BrushEnd.xyz - a;
                float t = saturate(dot(input.positionOS - a, ab) / max(dot(ab, ab), 1e-10));
                float d = distance(input.positionOS, a + ab * t);

                // 가장자리 폭은 최소 1.5텍셀(fwidth: 캔버스 한 픽셀만큼 d가 변하는 양). 작은 붓도 계단 없이 매끈합니다.
                float soft = max(_BrushRadius * (1.0 - _BrushHardness), fwidth(d) * 1.5);
                float alpha = 1.0 - smoothstep(_BrushRadius - soft * 0.5, _BrushRadius + soft * 0.5, d);
                // 브러시가 닿은 면과 반대쪽을 향하는 면(얇은 손, 몸 뒤쪽)에는 번지지 않게 합니다.
                float facing = dot(normalize(input.normalOS), _BrushNormal.xyz);
                alpha *= smoothstep(-0.1, 0.25, facing);
                if (_ClipBits > 0.5)
                    alpha *= GroupCoverage(input.uv, _ClipBits);

                clip(alpha - 0.001);
                float3 color = _EraseMode > 0.5
                    ? SAMPLE_TEXTURE2D_LOD(_BaseTex, sampler_BaseTex, input.uv, 0).rgb
                    : _BrushColor.rgb;
                return half4(color, alpha * _BrushColor.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Coverage"
            // UV 섬이 차지하는 픽셀을 1로 표시합니다. Dilate 패스가 여백을 구분하는 데 씁니다.

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            half4 Frag(Varyings input) : SV_Target { return 1.0h; }
            ENDHLSL
        }

        Pass
        {
            Name "PartFill"
            // 경계 텍셀은 반투명으로 섞어 칠합니다 (캔버스 알파는 1 유지).
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            // Graphics.Blit으로 캔버스 전체를 덮어 그리며, _PartMask의 부위 ID가 _PartBits에 든 텍셀만 칠합니다.
            // (_PartBits = CharacterParts.FillGroupBits: 부위 ID마다 1 << ID, 하의처럼 여러 부위를 한 번에 칠함)
            // 경계 계산은 위의 GroupCoverage (붓의 선 안에만 칠하기와 같은 선).
            // (Properties 블록이 없어 Blit이 _MainTex를 연결하지 않으므로 마스크는 이름을 정해 직접 넘깁니다.)
            // 마스크가 이미 여백까지 넓혀져 있으므로 이음새 여백도 함께 칠해집니다.

            HLSLPROGRAM
            #pragma vertex VertBlit
            #pragma fragment Frag

            float4 _FillColor;      // 선형 색
            float _PartBits;

            struct BlitAttributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct BlitVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            BlitVaryings VertBlit(BlitAttributes input)
            {
                BlitVaryings o;
                o.positionCS = UVToClip(input.uv);
                o.uv = input.uv;
                return o;
            }

            half4 Frag(BlitVaryings input) : SV_Target
            {
                float alpha = GroupCoverage(input.uv, _PartBits);
                clip(alpha - 0.001);
                return half4(_FillColor.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
