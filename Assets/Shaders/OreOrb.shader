Shader "AutoChess/OreOrb"
{
    // 晶矿光球着色器（方案 A：程序化球体，不依赖任何贴图）
    // 一层材质里叠四种观感：
    //   1. 主体半透明（_BaseColor × _Opacity）
    //   2. 中心压暗（正对视线处按 _CoreDark 压暗，向轮廓恢复原色 → 玻璃珠"里面有东西"的纵深）
    //   3. 边缘白描边（菲涅尔：法线越侧向视线越亮，_RimPower 控制白边收得多紧）
    //   4. 固定方向高光（_LightDir 世界系，屏幕左上；不读场景灯 → 三档观感由材质参数锁定）
    // 同一 shader 配两份材质叠成"外壳 + 内核"两个球：外壳走透明队列 3000，内核材质在脚本里改 renderQueue=2999 先画。
    Properties
    {
        _BaseColor ("Base Color (主体色)", Color) = (0.86, 0.88, 0.92, 1)
        _RimColor ("Rim Color (描边色)", Color) = (1, 1, 1, 1)
        _RimPower ("Rim Power (描边锐度)", Range(0.5, 8)) = 3.0
        _RimStrength ("Rim Strength (描边强度)", Range(0, 3)) = 1.6
        _CoreDark ("Center Darken (中心压暗)", Range(0, 1)) = 0.35
        _SpecColor ("Spec Color (高光色)", Color) = (1, 1, 1, 1)
        _SpecPower ("Spec Power (高光锐度)", Range(1, 256)) = 80
        _SpecStrength ("Spec Strength (高光强度)", Range(0, 4)) = 1.5
        _Emission ("Emission (发光增益)", Range(0, 4)) = 0.6
        _Opacity ("Opacity (整体不透明度)", Range(0, 1)) = 0.5
        _LightDir ("Spec Light Dir (高光方向·世界系)", Vector) = (-0.5, 0.7, -0.5, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back                       // 只画正面：外壳的背面会盖住内核，必须剔除
            ZWrite Off                      // 半透明不写深度
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _RimColor;
                half  _RimPower;
                half  _RimStrength;
                half  _CoreDark;
                half4 _SpecColor;
                half  _SpecPower;
                half  _SpecStrength;
                half  _Emission;
                half  _Opacity;
                half4 _LightDir;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half3  normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3  normalWS   : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
            };

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                OUT.normalWS = normalize(mul(IN.normalOS, (float3x3)unity_WorldToObject));
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                half3 N = normalize(IN.normalWS);
                half3 V = normalize(_WorldSpaceCameraPos - IN.positionWS);
                half  NV = saturate(dot(N, V));              // 1=正对视线(球心)  0=侧沿(轮廓)

                // 边缘白描边：越靠轮廓越亮
                half rim = pow(1.0 - NV, _RimPower) * _RimStrength;

                // 主体：正对视线处按 _CoreDark 压暗，向轮廓恢复原色
                half3 base = _BaseColor.rgb * lerp(1.0 - _CoreDark, 1.0, NV);

                // 高光：固定世界方向，Blinn-Phong 半程向量
                half3 L = normalize(_LightDir.xyz);
                half3 H = normalize(L + V);
                half  spec = pow(saturate(dot(N, H)), _SpecPower) * _SpecStrength;

                half3 col = (base + _RimColor.rgb * rim + _SpecColor.rgb * spec) * (1.0 + _Emission);
                half  alpha = saturate(_Opacity + rim * 0.4);  // 轮廓处更实，中心更透
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
