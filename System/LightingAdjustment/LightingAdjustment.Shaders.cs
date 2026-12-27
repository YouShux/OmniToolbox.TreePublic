using System.Runtime.InteropServices;

namespace OmniToolbox.TreePublic;

public sealed partial class LightingAdjustment
{
    [StructLayout(LayoutKind.Sequential)]
    internal record struct ShaderParams
    {
        public float ExposureGain;
        public float Contrast;
        public float ShoulderStart;
        public float KeepColor;
        public float GlareIntensity;
        public float GlareThresholdScale;
        public float GlareSoftKnee;
        public float GlarePeakCap;

        public const uint BYTE_SIZE = 32;

        public static ShaderParams From(Settings settings)
        {
            var glareIntensity = Math.Clamp(settings.GlareIntensity, 0f, 1.5f);
            var glareThreshold = Math.Clamp(settings.GlareThreshold, 0.5f, 4.0f);
            var exposureEv = Math.Clamp(settings.ExposureEv, -2.0f, 1.0f);
            var suppression = Math.Clamp(settings.HighlightSuppression, 0f, 1f);
            var rolloffStart = 0.99f - 0.54f * suppression;
            var isVanillaGlare = MathF.Abs(glareIntensity - 1.0f) < 0.001f &&
                                 MathF.Abs(glareThreshold - 1.0f) < 0.001f &&
                                 suppression <= 0.001f;

            return new ShaderParams
            {
                ExposureGain        = MathF.Pow(2f, exposureEv),
                Contrast            = 1.0f,
                ShoulderStart       = suppression > 0.001f ? rolloffStart * rolloffStart : 1.0f,
                KeepColor           = suppression > 0.001f ? 0.35f : 0f,
                GlareIntensity      = glareIntensity,
                GlareThresholdScale = glareThreshold,
                GlareSoftKnee       = isVanillaGlare || glareIntensity <= 0.001f ? 0f : 0.35f,
                GlarePeakCap        = isVanillaGlare || glareIntensity <= 0.001f ? 0f : 2.0f
            };
        }
    }

    internal static class Shaders
    {
        public const string TONE_MAPPING_PATH = "shader/sm5/posteffect/ToneMapping.shcd";
        public const uint TONE_MAPPING_CRC = 0x85E777EF;

        public const string BRIGHT_PASS_UPDATE_PATH = "shader/sm5/posteffect/brightpassfilterupdate.shcd";
        public const uint BRIGHT_PASS_UPDATE_CRC = 0xD31DE90F;

        public const string BRIGHT_PASS_LEGACY_PATH = "shader/sm5/posteffect/BrightPassFilter.shcd";
        public const uint BRIGHT_PASS_LEGACY_CRC = 0x830999CB;

        // 匹配 shader/sm5/posteffect/ToneMapping.shcd 的输入签名（t0/s0、t1/s1、b0、b1），自定义参数走 b13 并在下个着色器恢复。
        public const string TONE_MAPPING_HLSL =
            """
            cbuffer cCommonTexParam : register(b0) { float4 cCommonTexParam; };
            cbuffer cToneMapParam : register(b1) { float4 cToneMapParam[2]; };
            cbuffer LightingParams : register(b13)
            {
                float ExposureGain;
                float Contrast;
                float ShoulderStart;
                float KeepColor;
                float GlareIntensity;
                float GlareThresholdScale;
                float GlareSoftKnee;
                float GlarePeakCap;
            };

            Texture2D<float4> sInputT : register(t0);
            SamplerState sInputS : register(s0);
            Texture2D<float4> sToneMapT : register(t1);
            SamplerState sToneMapS : register(s1);

            static const float3 GameLumaWeights = float3(0.298910, 0.586610, 0.114480);
            static const float3 LumaWeights = float3(0.2126, 0.7152, 0.0722);
            static const float MidGray = 0.18;

            float Compress(float value)
            {
                float range = max(1.0 - ShoulderStart, 1e-5);
                float over = max(value - ShoulderStart, 0.0) / range;
                return value > ShoulderStart ? ShoulderStart + range * over / (1.0 + over) : value;
            }

            float3 ApplyShoulder(float3 color)
            {
                if (ShoulderStart >= 1.0)
                    return color;

                float3 natural = float3(Compress(color.r), Compress(color.g), Compress(color.b));
                float peak = max(color.r, max(color.g, color.b));
                float3 kept = peak > ShoulderStart ? color * (Compress(peak) / peak) : color;
                return lerp(natural, kept, KeepColor);
            }

            float4 main(float4 position : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET
            {
                float4 source = sInputT.Sample(sInputS, uv);
                float3 color = max(source.rgb, 0.0) * cCommonTexParam.y;
                color *= color;

                float luma = saturate(dot(color, GameLumaWeights) * cToneMapParam[0].z);
                float curve = lerp(cToneMapParam[1].x, cToneMapParam[1].y, luma);
                color *= sToneMapT.Sample(sToneMapS, float2(curve, 0.5)).rgb;

                if (ExposureGain != 1.0)
                    color *= ExposureGain;

                if (Contrast != 1.0)
                {
                    float y = dot(color, LumaWeights);
                    if (y > 0.0)
                        color *= (MidGray * pow(y / MidGray, Contrast)) / y;
                }

                color = ApplyShoulder(color);
                return float4(sqrt(max(color, 0.0)), source.a);
            }
            """;

        // 与 shader/sm5/posteffect/brightpassfilterupdate.shcd 保持相同的 t1.xyw 采样语义（w 分量参与法线权重）。
        public const string BRIGHT_PASS_UPDATE_HLSL =
            """
            cbuffer cBrightPassParam : register(b0) { float4 cBrightPassParam; };
            cbuffer LightingParams : register(b13)
            {
                float ExposureGain;
                float Contrast;
                float ShoulderStart;
                float KeepColor;
                float GlareIntensity;
                float GlareThresholdScale;
                float GlareSoftKnee;
                float GlarePeakCap;
            };

            Texture2D<float4> sInputT : register(t0);
            SamplerState sInputS : register(s0);
            Texture2D<float4> sGeometryT : register(t1);
            SamplerState sGeometryS : register(s1);

            float4 main(float4 position : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET
            {
                float4 source = sInputT.Sample(sInputS, uv);
                if (GlareIntensity <= 0.0)
                    return float4(0.0, 0.0, 0.0, source.a);

                float4 geom = sGeometryT.Sample(sGeometryS, uv);
                float depthWeight = 1.0 - (1.0 / (dot(float2(6502.5, 25.5), geom.xy) + 2.0));
                float normalWeight = 1.0 - geom.w * geom.w;

                float3 color = sqrt(max(source.rgb, 0.0)) * source.a;
                color *= depthWeight * normalWeight;

                float avg = dot(color, float3(0.333333, 0.333333, 0.333333));
                float thresh = cBrightPassParam.x * GlareThresholdScale;
                float weight;
                if (GlareSoftKnee > 0.0 && thresh > 0.0)
                {
                    float knee = thresh * GlareSoftKnee;
                    weight = smoothstep(thresh - knee, thresh + knee, avg);
                }
                else
                {
                    weight = avg >= thresh ? 1.0 : 0.0;
                }

                color *= weight;

                if (GlarePeakCap > 0.0)
                {
                    float peak = max(color.r, max(color.g, color.b));
                    float start = GlarePeakCap * 0.5;
                    if (peak > start)
                    {
                        float range = max(GlarePeakCap - start, 1e-5);
                        float over = (peak - start) / range;
                        float capped = start + range * over / (1.0 + over);
                        color *= capped / peak;
                    }
                }

                return float4(color * GlareIntensity, source.a);
            }
            """;

        // 与 shader/sm5/posteffect/BrightPassFilter.shcd 保持相同语义（输入未开方）。
        public const string BRIGHT_PASS_LEGACY_HLSL =
            """
            cbuffer cBrightPassParam : register(b0) { float4 cBrightPassParam; };
            cbuffer LightingParams : register(b13)
            {
                float ExposureGain;
                float Contrast;
                float ShoulderStart;
                float KeepColor;
                float GlareIntensity;
                float GlareThresholdScale;
                float GlareSoftKnee;
                float GlarePeakCap;
            };

            Texture2D<float4> sInputT : register(t0);
            SamplerState sInputS : register(s0);
            Texture2D<float4> sGeometryT : register(t1);
            SamplerState sGeometryS : register(s1);

            float4 main(float4 position : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET
            {
                float4 source = sInputT.Sample(sInputS, uv);
                if (GlareIntensity <= 0.0)
                    return float4(0.0, 0.0, 0.0, source.a);

                float4 geom = sGeometryT.Sample(sGeometryS, uv);
                float depthWeight = 1.0 - (1.0 / (dot(float2(6502.5, 25.5), geom.xy) + 2.0));
                float normalWeight = 1.0 - geom.w * geom.w;

                float3 color = source.rgb * source.a;
                color *= depthWeight * normalWeight;

                float avg = dot(color, float3(0.333333, 0.333333, 0.333333));
                float thresh = cBrightPassParam.x * GlareThresholdScale;
                float weight;
                if (GlareSoftKnee > 0.0 && thresh > 0.0)
                {
                    float knee = thresh * GlareSoftKnee;
                    weight = smoothstep(thresh - knee, thresh + knee, avg);
                }
                else
                {
                    weight = avg >= thresh ? 1.0 : 0.0;
                }

                color *= weight;

                if (GlarePeakCap > 0.0)
                {
                    float peak = max(color.r, max(color.g, color.b));
                    float start = GlarePeakCap * 0.5;
                    if (peak > start)
                    {
                        float range = max(GlarePeakCap - start, 1e-5);
                        float over = (peak - start) / range;
                        float capped = start + range * over / (1.0 + over);
                        color *= capped / peak;
                    }
                }

                return float4(color * GlareIntensity, source.a);
            }
            """;
    }
}
