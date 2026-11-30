#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

internal sealed unsafe partial class Koi3DAquariumRenderer
{
    static byte[] BuildBackWallBuffer(int w, int h, bool light, bool classic = false)
    {
        var buf = new byte[w * h * 4];
        // classic=false: 清泉冰青 / 幽蓝墨青; classic=true: 经典宋瓷墨青
        Vector3 cTop = classic
            ? (light ? new Vector3(178, 198, 194) : new Vector3(28, 55, 61))
            : (light ? new Vector3(204, 227, 238) : new Vector3(24, 62, 78));
        Vector3 cMid = classic
            ? (light ? new Vector3(157, 183, 179) : new Vector3(14, 34, 40))
            : (light ? new Vector3(184, 214, 228) : new Vector3(11, 35, 50));
        Vector3 cBot = classic
            ? (light ? new Vector3(122, 150, 148) : new Vector3(6, 17, 21))
            : (light ? new Vector3(146, 182, 198) : new Vector3(5, 16, 27));

        for (int y = 0; y < h; y++)
        {
            float fy = (float)y / Math.Max(1, h - 1);
            Vector3 baseCol = fy < 0.55f
                ? Vector3.Lerp(cTop, cMid, fy / 0.55f)
                : Vector3.Lerp(cMid, cBot, (fy - 0.55f) / 0.45f);
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                float fx = (float)x / Math.Max(1, w - 1);
                float m1 = MathF.Exp(-((fx - 0.57f) * (fx - 0.57f) / 0.16f + (fy - 0.22f) * (fy - 0.22f) / 0.18f));
                float m2 = MathF.Exp(-((fx - 0.22f) * (fx - 0.22f) / 0.12f + (fy - 0.72f) * (fy - 0.72f) / 0.14f));
                Vector3 col = light
                    ? Vector3.Lerp(baseCol, classic ? new Vector3(124, 148, 148) : new Vector3(162, 198, 214), m1 * 0.09f + m2 * 0.07f)
                    : Vector3.Lerp(baseCol, classic ? new Vector3(110, 178, 172) : new Vector3(68, 152, 178), m1 * 0.15f + m2 * 0.07f);

                // Subtle diagonal Tyndall underwater god rays from upper-right water surface (zero runtime cost).
                float rayCoord = (fx - 0.64f) + fy * 0.34f;
                float ray1 = MathF.Exp(-MathF.Pow((rayCoord + 0.02f) / 0.11f, 2f));
                float ray2 = MathF.Exp(-MathF.Pow((rayCoord - 0.19f) / 0.075f, 2f)) * 0.72f;
                float ray3 = MathF.Exp(-MathF.Pow((rayCoord + 0.26f) / 0.09f, 2f)) * 0.45f;
                float rayFade = MathF.Pow(1f - fy, 1.35f) * (ray1 + ray2 + ray3);
                Vector3 rayTint = classic
                    ? (light ? new Vector3(236, 246, 244) : new Vector3(122, 186, 180))
                    : (light ? new Vector3(232, 246, 252) : new Vector3(118, 198, 218));
                col = Vector3.Lerp(col, rayTint, Math.Clamp(rayFade * (light ? (classic ? 0.18f : 0.11f) : 0.17f), 0f, 0.22f));

                // Soft Song-dynasty distant misty ink-wash mountain ridge for foreground/background depth.
                float ridgeY = 0.76f
                    - 0.09f * MathF.Exp(-MathF.Pow((fx - 0.24f) / 0.18f, 2f))
                    - 0.06f * MathF.Exp(-MathF.Pow((fx - 0.74f) / 0.22f, 2f))
                    - 0.025f * MathF.Sin(fx * 9.5f + 0.8f);
                if (fy > ridgeY)
                {
                    float depth = Math.Clamp((fy - ridgeY) / 0.16f, 0f, 1f);
                    float mist = depth * (1f - depth * 0.35f) * (light ? 0.14f : 0.20f);
                    Vector3 ridgeCol = classic
                        ? (light ? new Vector3(112, 138, 140) : new Vector3(8, 22, 27))
                        : (light ? new Vector3(142, 176, 194) : new Vector3(7, 20, 32));
                    col = Vector3.Lerp(col, ridgeCol, mist);
                }

                int idx = row + x * 4;
                buf[idx + 0] = (byte)Math.Clamp(col.Z, 0, 255);
                buf[idx + 1] = (byte)Math.Clamp(col.Y, 0, 255);
                buf[idx + 2] = (byte)Math.Clamp(col.X, 0, 255);
                buf[idx + 3] = 255;
            }
        }
        return buf;
    }

    static float OrganicBlob(float u, float v, float cu, float cv, float ru, float rv, float tilt, float warpAmt)
    {
        // Domain-warped organic ink-wash mask (breaks rigid ellipse symmetry)
        float wu = u + (MathF.Sin(v * 15.0f + u * 6.5f) * 0.55f + MathF.Cos(v * 23.0f - u * 9.0f) * 0.45f) * warpAmt;
        float wv = v + (MathF.Cos(u * 13.5f + v * 7.5f) * 0.55f + MathF.Sin(u * 21.0f - v * 11.0f) * 0.45f) * warpAmt * 1.15f;
        float du = wu - cu;
        float dv = wv - cv;
        float c = MathF.Cos(tilt), s = MathF.Sin(tilt);
        float rx = (du * c - dv * s) / ru;
        float ry = (du * s + dv * c) / rv;
        float d2 = rx * rx + ry * ry;
        return d2 >= 1f ? 0f : (1f - d2) * (1f - d2 * 0.35f);
    }

    static uint[] BuildChineseKoiTexture(int size, int variant = 0)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / size;
            float belly = MathF.Exp(-MathF.Pow((v - 0.75f) / 0.16f, 2f));
            float dorsal = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.20f, 2f));
            float r, g, b;
            if (variant == 1) // 招财鎏金：高光香槟金 + 珍珠白腹
            {
                r = 255f - belly * 4f;
                g = 232f + belly * 16f;
                b = 148f + belly * 86f;
            }
            else if (variant == 3) // 冰瓷青鲤：清透天青白瓷底 + 玉白鱼腹
            {
                r = 238f + belly * 12f;
                g = 246f + belly * 6f;
                b = 252f - belly * 4f;
            }
            else if (variant == 4) // 琉璃金鲤：纯净冰玉珍珠白底（与普通黄鱼彻底拉开色系）
            {
                r = 246f + belly * 8f;
                g = 250f + belly * 5f;
                b = 254f;
            }
            else if (variant == 5) // 墨玉金龙：温润玄墨青玉底 + 银玉腹（深色模式也有通透立体感）
            {
                r = 48f + belly * 72f;
                g = 72f + belly * 82f;
                b = 84f + belly * 88f;
            }
            else // 经典红白 / 水墨昭和：宣纸玉白底
            {
                r = 252f - belly * 30f;
                g = 249f - belly * 22f;
                b = 244f - belly * 15f;
            }

            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float pr = r, pg = g, pb = b;

                if (variant == 1) // 02 招财鎏金：流云赤金背脊 + 香槟金侧身 + 金属珠光
                {
                    float goldFlow = MathF.Max(
                        OrganicBlob(u, v, 0.24f, 0.24f, 0.22f, 0.22f, 0.25f, 0.032f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.56f, 0.27f, 0.26f, 0.23f, -0.22f, 0.036f),
                            OrganicBlob(u, v, 0.84f, 0.23f, 0.16f, 0.19f, 0.18f, 0.028f)));
                    float ridge = MathF.Max(0f, dorsal * (0.45f + 0.55f * goldFlow));
                    if (ridge > 0.02f)
                    {
                        float k = MathF.Min(0.92f, ridge * 1.25f);
                        // Warm luminous amber-gold (high brightness, zero muddy brown)
                        pr = pr * (1f - k) + 252f * k;
                        pg = pg * (1f - k) + 184f * k;
                        pb = pb * (1f - k) + 46f * k;
                    }
                    // Warm vermilion-gold accent along head & shoulder
                    float sheen = OrganicBlob(u, v, 0.34f, 0.22f, 0.16f, 0.13f, -0.30f, 0.024f);
                    if (sheen > 0.05f)
                    {
                        float k = MathF.Min(0.55f, sheen * 0.85f);
                        pr = pr * (1f - k) + 246f * k;
                        pg = pg * (1f - k) + 132f * k;
                        pb = pb * (1f - k) + 28f * k;
                    }
                }
                else if (variant == 2) // 03 水墨昭和：斜向泼墨黑流云 + 朱砂绯红点缀
                {
                    float hi = MathF.Max(
                        OrganicBlob(u, v, 0.17f, 0.23f, 0.14f, 0.19f, 0.32f, 0.030f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.52f, 0.28f, 0.19f, 0.21f, -0.40f, 0.038f),
                            OrganicBlob(u, v, 0.84f, 0.24f, 0.12f, 0.16f, 0.25f, 0.026f)));
                    if (hi > 0.02f)
                    {
                        float k = MathF.Min(1f, hi * 1.55f);
                        pr = pr * (1f - k) + 228f * k;
                        pg = pg * (1f - k) + 52f * k;
                        pb = pb * (1f - k) + 24f * k;
                    }
                    // Flowing asymmetrical sumi ink strokes sweeping diagonally across spine
                    float sumi = MathF.Max(
                        OrganicBlob(u, v, 0.34f, 0.21f, 0.13f, 0.23f, 0.62f, 0.042f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.69f, 0.29f, 0.14f, 0.22f, -0.58f, 0.042f),
                            OrganicBlob(u, v, 0.10f, 0.28f, 0.055f, 0.09f, 0.45f, 0.020f)));
                    if (sumi > 0.06f)
                    {
                        float k = MathF.Min(0.92f, sumi * 1.75f);
                        pr = pr * (1f - k) + 22f * k;
                        pg = pg * (1f - k) + 25f * k;
                        pb = pb * (1f - k) + 34f * k;
                    }
                }
                else if (variant == 3) // 04 冰瓷青鲤 (Asagi)：天青蓝背脊网纹 + 体侧珊瑚绯红晕染
                {
                    float blueMask = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.17f, 2f)) *
                        Math.Clamp((u - 0.11f) / 0.12f, 0f, 1f) *
                        Math.Clamp((0.97f - u) / 0.10f, 0f, 1f);
                    // Add gentle organic edge wave to the celadon saddle
                    float waveEdge = 0.88f + 0.12f * MathF.Sin(u * 18f + v * 12f);
                    float bK = MathF.Min(0.95f, blueMask * waveEdge * 1.15f);
                    if (bK > 0.02f)
                    {
                        // Ice-porcelain celadon blue (#5C9ED6 -> #3570A8 along spine)
                        float deep = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.085f, 2f));
                        float cr = 112f - deep * 44f;
                        float cg = 176f - deep * 46f;
                        float cb = 224f - deep * 24f;
                        pr = pr * (1f - bK) + cr * bK;
                        pg = pg * (1f - bK) + cg * bK;
                        pb = pb * (1f - bK) + cb * bK;
                    }
                    // Delicate coral-vermilion blush along lateral flanks & cheeks (classic Asagi)
                    float flank = MathF.Max(
                        OrganicBlob(u, v, 0.20f, 0.43f, 0.14f, 0.09f, -0.15f, 0.024f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.20f, 0.07f, 0.14f, 0.09f, 0.15f, 0.024f),
                            MathF.Max(
                                OrganicBlob(u, v, 0.56f, 0.46f, 0.26f, 0.075f, 0.08f, 0.028f),
                                OrganicBlob(u, v, 0.56f, 0.04f, 0.26f, 0.075f, -0.08f, 0.028f))));
                    if (flank > 0.03f)
                    {
                        float fk = MathF.Min(0.82f, flank * 1.35f) * (1f - belly * 0.5f);
                        pr = pr * (1f - fk) + 242f * fk;
                        pg = pg * (1f - fk) + 88f * fk;
                        pb = pb * (1f - fk) + 64f * fk;
                    }
                }
                else if (variant == 4) // 05 琉璃金鲤：纯珍珠白玉身 + 细长鎏金龙脊线 + 额顶金印（高反差白金贵族感）
                {
                    float crown = OrganicBlob(u, v, 0.16f, 0.25f, 0.09f, 0.10f, 0f, 0.016f);
                    float spineDist = MathF.Abs(v - (0.25f + MathF.Sin(u * 10f) * 0.018f));
                    float goldRibbon = u > 0.12f && u < 0.88f ? Math.Clamp(1f - spineDist / 0.068f, 0f, 1f) : 0f;
                    float goldMark = MathF.Max(crown * 1.25f, goldRibbon * 0.96f);
                    if (goldMark > 0.03f)
                    {
                        float k = MathF.Min(0.96f, goldMark);
                        pr = pr * (1f - k) + 255f * k;
                        pg = pg * (1f - k) + 206f * k;
                        pb = pb * (1f - k) + 52f * k;
                    }
                    // Delicate champagne-gold shimmer filigree along upper shoulders
                    float filigree = MathF.Max(
                        OrganicBlob(u, v, 0.44f, 0.35f, 0.16f, 0.035f, -0.18f, 0.014f),
                        OrganicBlob(u, v, 0.44f, 0.15f, 0.16f, 0.035f, 0.18f, 0.014f));
                    if (filigree > 0.04f)
                    {
                        float fk = MathF.Min(0.68f, filigree * 1.15f);
                        pr = pr * (1f - fk) + 255f * fk;
                        pg = pg * (1f - fk) + 224f * fk;
                        pb = pb * (1f - fk) + 112f * fk;
                    }
                }
                else if (variant == 5) // 06 墨玉金龙：青墨玉底 + 背脊及双侧体表流金龙云纹
                {
                    float spineDist = MathF.Abs(v - (0.25f + MathF.Sin(u * 11f) * 0.026f));
                    float spineRibbon = u > 0.08f && u < 0.90f ? Math.Clamp(1f - spineDist / 0.062f, 0f, 1f) : 0f;
                    float sideGold = MathF.Max(
                        MathF.Max(
                            OrganicBlob(u, v, 0.26f, 0.41f, 0.15f, 0.075f, -0.22f, 0.022f),
                            OrganicBlob(u, v, 0.58f, 0.43f, 0.19f, 0.068f, 0.18f, 0.024f)),
                        MathF.Max(
                            OrganicBlob(u, v, 0.26f, 0.09f, 0.15f, 0.075f, 0.22f, 0.022f),
                            OrganicBlob(u, v, 0.58f, 0.07f, 0.19f, 0.068f, -0.18f, 0.024f)));
                    float dragonGold = MathF.Max(
                        MathF.Max(spineRibbon * 0.92f, sideGold * 0.85f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.18f, 0.25f, 0.13f, 0.13f, 0.16f, 0.024f),
                            OrganicBlob(u, v, 0.50f, 0.25f, 0.20f, 0.11f, -0.18f, 0.026f)));
                    if (dragonGold > 0.03f)
                    {
                        float k = MathF.Min(0.96f, dragonGold * 1.55f) * (1f - belly * 0.40f);
                        pr = pr * (1f - k) + 244f * k;
                        pg = pg * (1f - k) + 200f * k;
                        pb = pb * (1f - k) + 86f * k;
                    }
                }
                else // 01 经典红白 (Kohaku)：瓷白底 + 流动朱砂红云斑 + 精致墨点
                {
                    float hi = MathF.Max(
                        OrganicBlob(u, v, 0.15f, 0.25f, 0.13f, 0.19f, 0.18f, 0.024f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.44f, 0.24f, 0.21f, 0.25f, -0.22f, 0.032f),
                            MathF.Max(
                                OrganicBlob(u, v, 0.76f, 0.26f, 0.16f, 0.21f, 0.20f, 0.028f),
                                OrganicBlob(u, v, 0.90f, 0.25f, 0.10f, 0.14f, 0f, 0.018f))));
                    if (hi > 0.02f)
                    {
                        float k = MathF.Min(1f, hi * 1.50f);
                        pr = pr * (1f - k) + 234f * k;
                        pg = pg * (1f - k) + 56f * k;
                        pb = pb * (1f - k) + 24f * k;
                    }

                    float sumi = MathF.Max(
                        MathF.Max(EllipseMask(u, v, 0.30f, 0.14f, 0.028f, 0.022f), EllipseMask(u, v, 0.31f, 0.37f, 0.025f, 0.019f)),
                        MathF.Max(EllipseMask(u, v, 0.65f, 0.17f, 0.028f, 0.022f), EllipseMask(u, v, 0.67f, 0.34f, 0.024f, 0.018f)));
                    if (sumi > 0.1f)
                    {
                        float k = MathF.Min(0.88f, sumi * 1.6f);
                        pr *= 1f - k; pg *= 1f - k; pb *= 1f - k;
                    }
                }

                // Delicate reticulated scale luster (enhanced porcelain net on Asagi, metallic glint on Gold)
                if (u > 0.18f && belly < 0.75f)
                {
                    float sx = u * 26f;
                    float sy = v * 26f + ((int)sx % 2) * 0.5f;
                    float fx = sx - MathF.Floor(sx) - 0.5f;
                    float fy = sy - MathF.Floor(sy) - 0.5f;
                    float d = MathF.Sqrt(fx * fx + fy * fy);
                    if (d > 0.35f && d < 0.47f)
                    {
                        float scaleBoost = variant is 3 or 5 ? 0.30f : (variant is 1 or 4 ? 0.26f : 0.18f);
                        float edge = (1f - belly) * scaleBoost;
                        if (variant == 3)
                        {
                            // Crisp icy-white porcelain scale rim on Asagi back
                            pr = Math.Clamp(pr + (fx > 0 ? -24f : 42f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -16f : 44f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -8f : 48f) * edge, 0, 255);
                        }
                        else if (variant == 1)
                        {
                            // Metallic gold scale sparkle
                            pr = Math.Clamp(pr + (fx > 0 ? -28f : 36f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -24f : 32f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -18f : 26f) * edge, 0, 255);
                        }
                        else
                        {
                            pr = Math.Clamp(pr + (fx > 0 ? -36f : 18f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -30f : 16f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -24f : 14f) * edge, 0, 255);
                        }
                    }
                }

                tex[y * size + x] = 0xFF000000u | ((uint)Math.Clamp((int)pr, 0, 255) << 16) | ((uint)Math.Clamp((int)pg, 0, 255) << 8) | (uint)Math.Clamp((int)pb, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildMiniKoiTexture(int size, int variant)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / size;
            float belly = Math.Clamp((v - 0.48f) / 0.45f, 0f, 1f);
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float r = 252f - belly * 8f, g = 248f - belly * 6f, b = 240f - belly * 4f;
                if (variant == 0)
                {
                    float hi = MathF.Max(EllipseMask(u, v, 0.18f, 0.25f, 0.17f, 0.27f),
                        MathF.Max(EllipseMask(u, v, 0.53f, 0.25f, 0.23f, 0.31f), EllipseMask(u, v, 0.84f, 0.25f, 0.15f, 0.23f)));
                    float blend = Math.Clamp(hi * 1.45f, 0f, 1f);
                    r = r * (1f - blend) + (234f - u * 14f) * blend;
                    g = g * (1f - blend) + (62f + u * 18f) * blend;
                    b = b * (1f - blend) + 26f * blend;
                }
                else if (variant == 1)
                {
                    float dorsal = Math.Clamp((0.62f - v) / 0.28f, 0f, 1f);
                    r = r * (1f - dorsal) + (246f - u * 14f) * dorsal;
                    g = g * (1f - dorsal) + (132f + u * 48f) * dorsal;
                    b = b * (1f - dorsal) + (34f + u * 18f) * dorsal;
                }
                else
                {
                    float hi = Math.Clamp(EllipseMask(u, v, 0.19f, 0.25f, 0.16f, 0.25f) * 1.45f, 0f, 1f);
                    float sumi = Math.Clamp(EllipseMask(u, v, 0.56f, 0.25f, 0.16f, 0.20f) * 1.45f, 0f, 1f);
                    r = r * (1f - hi) + 232f * hi;
                    g = g * (1f - hi) + 60f * hi;
                    b = b * (1f - hi) + 26f * hi;
                    r = r * (1f - sumi) + 34f * sumi;
                    g = g * (1f - sumi) + 39f * sumi;
                    b = b * (1f - sumi) + 46f * sumi;
                }
                float scale = (u > 0.22f && u < 0.90f) ? MathF.Sin(u * MathF.PI * 22f) * MathF.Sin(v * MathF.PI * 16f) * 5.5f : 0f;
                float gill = MathF.Exp(-MathF.Pow((u - 0.23f) / 0.022f, 2f)) * (1f - MathF.Abs(v - 0.36f) * 2.2f);
                float shade = 1f - MathF.Max(0f, gill) * 0.14f;
                tex[y * size + x] = 0xFF000000u
                    | ((uint)Math.Clamp((int)(r * shade + scale), 0, 255) << 16)
                    | ((uint)Math.Clamp((int)(g * shade + scale), 0, 255) << 8)
                    | (uint)Math.Clamp((int)(b * shade + scale * 0.8f), 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildChineseFinTexture(int size, bool isTail, int variant = 0)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float fy = (float)y / size;
            for (int x = 0; x < size; x++)
            {
                float distFromRoot = 1f - (float)x / size;
                float r, g, b, a;
                switch (variant)
                {
                    case 1: // 招财鎏金：赤金根部 -> 香槟金薄纱
                        r = 242f + distFromRoot * 13f;
                        g = 172f + distFromRoot * 74f;
                        b = 46f + distFromRoot * 158f;
                        a = isTail ? Math.Clamp(0.92f - distFromRoot * 0.76f, 0.14f, 0.94f) : Math.Clamp(0.86f - distFromRoot * 0.74f, 0.08f, 0.88f);
                        break;
                    case 2: // 水墨昭和：烟墨根部 -> 宣纸银白薄纱
                        r = 56f + distFromRoot * 188f;
                        g = 62f + distFromRoot * 184f;
                        b = 70f + distFromRoot * 178f;
                        a = isTail ? Math.Clamp(0.94f - distFromRoot * 0.78f, 0.14f, 0.95f) : Math.Clamp(0.88f - distFromRoot * 0.76f, 0.08f, 0.89f);
                        break;
                    case 3: // 冰瓷青鲤：天青瓷根部 -> 冰白薄纱
                        r = 148f + distFromRoot * 102f;
                        g = 198f + distFromRoot * 54f;
                        b = 232f + distFromRoot * 23f;
                        a = isTail ? Math.Clamp(0.90f - distFromRoot * 0.76f, 0.13f, 0.92f) : Math.Clamp(0.84f - distFromRoot * 0.74f, 0.08f, 0.86f);
                        break;
                    case 4: // 琉璃金鲤：冰白玉透纱 + 鎏金丝脉
                        r = 244f + distFromRoot * 11f;
                        g = 248f + distFromRoot * 7f;
                        b = 254f;
                        a = isTail ? Math.Clamp(0.88f - distFromRoot * 0.64f, 0.18f, 0.92f) : Math.Clamp(0.82f - distFromRoot * 0.62f, 0.12f, 0.86f);
                        break;
                    case 5: // 墨玉金龙：玄墨青玉飘尾 + 暗金描边丝脉
                        r = 24f + distFromRoot * 52f;
                        g = 32f + distFromRoot * 58f;
                        b = 38f + distFromRoot * 62f;
                        a = isTail ? Math.Clamp(0.95f - distFromRoot * 0.72f, 0.18f, 0.96f) : Math.Clamp(0.90f - distFromRoot * 0.70f, 0.12f, 0.91f);
                        break;
                    default: // 经典红白：朱砂根部 -> 宣纸透白纱
                        r = (isTail ? 222f : 228f) + distFromRoot * (isTail ? 33f : 27f);
                        g = (isTail ? 52f : 68f) + distFromRoot * (isTail ? 195f : 182f);
                        b = (isTail ? 20f : 32f) + distFromRoot * (isTail ? 226f : 214f);
                        a = isTail ? Math.Clamp(0.95f - distFromRoot * 0.78f, 0.14f, 0.96f) : Math.Clamp(0.88f - distFromRoot * 0.76f, 0.08f, 0.90f);
                        break;
                }

                float fanY = (fy - 0.5f) * (1f + distFromRoot * 0.35f);
                float primaryRay = MathF.Pow(MathF.Abs(MathF.Sin(fanY * 42f)), 6f);
                float fineFilament = MathF.Pow(MathF.Abs(MathF.Sin(fanY * 84f + 0.6f)), 8f) * 0.55f;
                float rayMask = Math.Clamp(primaryRay + fineFilament, 0f, 1f);
                if (rayMask > 0.04f)
                {
                    float k = rayMask * (1f - distFromRoot * 0.58f) * 0.44f;
                    if (variant is 4 or 5)
                    {
                        r = r * (1f - k) + 252f * k;
                        g = g * (1f - k) + 216f * k;
                        b = b * (1f - k) + 114f * k;
                    }
                    else
                    {
                        r *= 1f - k * 0.18f; g *= 1f - k * 0.34f; b *= 1f - k * 0.38f;
                    }
                    a = MathF.Min(1f, a + rayMask * 0.14f * (1f - distFromRoot * 0.7f));
                }
                float hem = MathF.Exp(-MathF.Pow((distFromRoot - 0.90f) / 0.08f, 2f));
                if (hem > 0.05f)
                {
                    float hk = hem * 0.32f;
                    if (variant is 4 or 5)
                    {
                        r = r * (1f - hk) + 255f * hk; g = g * (1f - hk) + 232f * hk; b = b * (1f - hk) + 168f * hk;
                    }
                    else
                    {
                        r = r * (1f - hk) + 252f * hk; g = g * (1f - hk) + 252f * hk; b = b * (1f - hk) + 255f * hk;
                    }
                    a = MathF.Min(0.95f, a + hem * 0.08f);
                }

                tex[y * size + x] = ((uint)Math.Clamp((int)(a * 255), 0, 255) << 24)
                    | ((uint)Math.Clamp((int)r, 0, 255) << 16)
                    | ((uint)Math.Clamp((int)g, 0, 255) << 8)
                    | (uint)Math.Clamp((int)b, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildPlantLeafTexture(int size, int variant)
    {
        var tex = new uint[size * size];
        Vector3 rootCol = variant switch { 1 => new Vector3(36, 94, 72), 2 => new Vector3(28, 80, 62), _ => new Vector3(24, 74, 60) };
        Vector3 midCol = variant switch { 1 => new Vector3(72, 152, 104), 2 => new Vector3(54, 128, 92), _ => new Vector3(46, 122, 92) };
        Vector3 tipCol = variant switch { 1 => new Vector3(132, 198, 134), 2 => new Vector3(96, 168, 118), _ => new Vector3(94, 168, 124) };
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / Math.Max(1, size - 1);
            float frac = 1f - v;
            Vector3 baseCol = frac < 0.52f ? Vector3.Lerp(rootCol, midCol, frac / 0.52f) : Vector3.Lerp(midCol, tipCol, (frac - 0.52f) / 0.48f);
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / Math.Max(1, size - 1);
                float distCenter = MathF.Abs(u - 0.5f) * 2f;
                float midrib = MathF.Exp(-distCenter * distCenter * 38f) * (1f - frac * 0.35f);
                float veins = variant == 2 ? MathF.Sin((frac * 16f - distCenter * 5.2f) * MathF.PI) * 0.5f + 0.5f : MathF.Sin(u * MathF.PI * 12f) * 0.5f + 0.5f;
                float translucentEdge = MathF.Pow(distCenter, 2.2f) * (0.28f + frac * 0.42f);
                Vector3 col = baseCol + new Vector3(16f, 26f, 14f) * midrib * 0.55f + new Vector3(10f, 18f, 10f) * (veins - 0.5f) * (variant == 2 ? 0.32f : 0.22f) + new Vector3(18f, 28f, 16f) * translucentEdge;
                float grain = MathF.Sin(u * 19f + frac * 11f) * MathF.Cos(frac * 23f - u * 7f) * 4.5f;
                tex[y * size + x] = 0xFF000000u
                    | ((uint)Math.Clamp((int)(col.X + grain), 0, 255) << 16)
                    | ((uint)Math.Clamp((int)(col.Y + grain * 1.2f), 0, 255) << 8)
                    | (uint)Math.Clamp((int)(col.Z + grain * 0.8f), 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildRockeryTexture(int size)
    {
        // Blue-jade Qinglong slate with crisp diagonal white quartz veins (legible in dark mode, refined mineral blue-grey in light mode).
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float fy = (float)y / size;
            float br = 132f - fy * 52f;
            float bg = 166f - fy * 58f;
            float bb = 174f - fy * 54f;
            float strata = MathF.Sin(fy * 42f) * 11f + MathF.Sin(fy * 17f) * 8f;
            for (int x = 0; x < size; x++)
            {
                float fx = (float)x / size;
                float diag = fx * 2.4f + fy * 1.7f + MathF.Sin(fy * 12f) * 0.14f;
                float vein = MathF.Pow(MathF.Max(0f, 1f - MathF.Abs(MathF.Sin(diag * 7.5f)) * 7.5f), 2f);
                float ridgeLight = fy < 0.28f ? (0.28f - fy) * 145f : 0f;
                float grain = MathF.Sin(fx * 29f + fy * 21f) * 5f;
                float r = br + strata + grain + ridgeLight + vein * 72f;
                float g = bg + strata + grain + ridgeLight + vein * 66f;
                float b = bb + strata + grain + ridgeLight + vein * 60f;
                tex[y * size + x] = 0xFF000000u | ((uint)Math.Clamp((int)r, 0, 255) << 16) | ((uint)Math.Clamp((int)g, 0, 255) << 8) | (uint)Math.Clamp((int)b, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildSubstrateTexture(int size)
    {
        var tex = new uint[size * size];
        var rng = new Random(1024);
        for (int i = 0; i < tex.Length; i++)
        {
            int b = 34 + rng.Next(44);
            int warm = rng.Next(100) > 70 ? 10 : 2;
            tex[i] = 0xFF000000u | ((uint)(b + warm) << 16) | ((uint)(b + warm - 1) << 8) | (uint)(b + 4);
        }
        return tex;
    }

    static float EllipseMask(float x, float y, float cx, float cy, float rx, float ry)
    {
        float dx = (x - cx) / rx, dy = (y - cy) / ry;
        float d2 = dx * dx + dy * dy;
        return d2 >= 1f ? 0f : 1f - d2;
    }

    static float RandFloat() => (float)Random.Shared.NextDouble();
    static Vector3 SafeNormalize(Vector3 v, Vector3 fallback) => v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;


}
