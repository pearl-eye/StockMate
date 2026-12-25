using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StockMate.Windows;

/// <summary>
/// 复刻 icon_c_emblem.png 视觉语言的多层精工金属内嵌边框渲染器：
/// 外侧冷钢倒角高光 → 哑光深岩外翻边 → 外凹阴影槽 → 香槟哑金各向异性高光嵌线 → 内凹暗槽。
/// 窗口边框以空心环包裹在窗体外缘，零像素侵入标题栏文字、关闭按钮或内部表格。
/// </summary>
internal static class UiEmblemFrame
{
    private const int StraightSegments = 16;
    private const int CornerSegments = 10;
    private const int PerimeterSampleCount = (StraightSegments + CornerSegments) * 4;

    private enum RingShaderKind
    {
        Solid,
        OuterRim,
        CollarLip,
        InlaidBrass,
    }

    public static void DrawWindowBezel(bool compact = false, bool drawTitleDivider = false)
    {
        var min = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        if (size.X < UiTheme.Scaled(28f) || size.Y < UiTheme.Scaled(20f))
        {
            return;
        }

        var max = min + size;
        var draw = ImGui.GetWindowDrawList();
        var s = UiTheme.Scale;
        var bezel = UiTheme.GetBezelPalette();
        var baseRadius = UiTheme.Scaled(compact ? 8f : 10f);
        var collarOuter = UiTheme.Scaled(compact ? 6.2f : 8.0f);
        var wireOffset = UiTheme.Scaled(compact ? 2.2f : 2.8f);
        var wireThickness = UiTheme.Scaled(compact ? 1.55f : 2.05f);
        var expand = collarOuter + UiTheme.Scaled(compact ? 8f : 11f);

        draw.PushClipRect(min - new Vector2(expand), max + new Vector2(expand), false);

        // 1. 柔和外投影（纯空心环，严格位于窗体外缘之外）
        var shadowAlphaScale = bezel.IsLight ? 0.55f : 1.0f;
        DrawOutsetRing(draw, min, max, baseRadius, collarOuter + (1.3f * s), 2.6f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(0x000000u, 0.28f * shadowAlphaScale));
        DrawOutsetRing(draw, min, max, baseRadius, collarOuter + (3.4f * s), 3.0f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(0x000000u, 0.13f * shadowAlphaScale));
        DrawOutsetRing(draw, min, max, baseRadius, collarOuter + (5.8f * s), 3.2f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(0x000000u, 0.045f * shadowAlphaScale));

        // 2. 哑光深岩外翻边（从窗体边缘微叠 0.6px 向外延伸至 collarOuter，无像素缝隙）
        var innerOverlap = 0.6f * s;
        var collarCenter = (collarOuter - innerOverlap) * 0.5f;
        var collarThick = collarOuter + innerOverlap;
        DrawOutsetRing(draw, min, max, baseRadius, collarCenter, collarThick, RingShaderKind.CollarLip, bezel);

        // 3. 外凹暗槽与内凹暗槽（将香槟哑金线“嵌”入翻边凹槽中）
        var grooveGap = (wireThickness * 0.5f) + (0.55f * s);
        DrawOutsetRing(draw, min, max, baseRadius, wireOffset + grooveGap, 1.15f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(bezel.GrooveOuter, bezel.IsLight ? 0.62f : 0.88f));
        DrawOutsetRing(draw, min, max, baseRadius, MathF.Max(0.25f * s, wireOffset - grooveGap), 1.25f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(bezel.GrooveInner, bezel.IsLight ? 0.70f : 0.92f));

        // 4. 主内嵌香槟哑金连续金属环（各向异性顶边流光 + 右下回弹高光）
        DrawOutsetRing(draw, min, max, baseRadius, wireOffset, wireThickness, RingShaderKind.InlaidBrass, bezel);

        // 5. 最外侧冷钢精工倒角高光棱（左上亮、右下沉）
        DrawOutsetRing(draw, min, max, baseRadius, collarOuter - (0.35f * s), 1.15f * s, RingShaderKind.OuterRim, bezel);

        // 6. 可选：主窗口标题栏下方极细香槟哑金渐变分隔线（两侧渐隐，不碰侧栏/文字）
        if (drawTitleDivider)
        {
            var titleHeight = ImGui.GetFontSize() + (ImGui.GetStyle().FramePadding.Y * 2f);
            var dividerY = min.Y + titleHeight;
            var padX = UiTheme.Scaled(10f);
            if (max.X - min.X > (padX * 2f) + UiTheme.Scaled(40f) && dividerY < max.Y - UiTheme.Scaled(24f))
            {
                DrawFadingHorizontalLine(
                    draw,
                    min.X + padX,
                    max.X - padX,
                    dividerY,
                    1.0f * s,
                    bezel.BrassMid,
                    bezel.BrassHighlight,
                    bezel.IsLight ? 0.36f : 0.42f);
            }
        }

        draw.PopClipRect();
    }

    public static void DrawPlaqueCard(ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding)
    {
        var size = max - min;
        if (size.X < UiTheme.Scaled(60f) || size.Y < UiTheme.Scaled(60f))
        {
            return;
        }

        var s = UiTheme.Scale;
        var bezel = UiTheme.GetBezelPalette();
        var radius = Math.Clamp(rounding, 4f * s, MathF.Min(size.X, size.Y) * 0.45f);

        // 1. 卡片背后多层二次衰减阴影（参考 OmenTools AddGlowRect 衰减曲线）
        DrawSoftDropShadow(draw, min, max, radius, 10f * s, 4, bezel.IsLight ? 0.22f : 0.42f);

        // 2. 圆角对角拉丝暗岩底板（TL 柔和冷光 → BR 深邃暗影）
        DrawGradientRoundedRectFilled(
            draw,
            min,
            max,
            radius,
            UiTheme.RgbU32(bezel.CardTopLeft),
            UiTheme.RgbU32(bezel.CardTopRight),
            UiTheme.RgbU32(bezel.CardBottomRight),
            UiTheme.RgbU32(bezel.CardBottomLeft));

        // 3. 内嵌外翻边底带（对应 icon_c_emblem.png 外缘哑光深岩边框带）
        var outerLipCenter = 3.2f * s;
        var outerLipThick = 6.2f * s;
        DrawInsetRing(draw, min, max, radius, outerLipCenter, outerLipThick, RingShaderKind.CollarLip, bezel);

        // 4. 内嵌暗影凹槽 + 香槟哑金主嵌线 + 内部柔和沉降暗晕
        var wireInset = 6.6f * s;
        var wireThick = 2.15f * s;
        var grooveGap = (wireThick * 0.5f) + (0.6f * s);
        DrawInsetRing(draw, min, max, radius, wireInset - grooveGap, 1.2f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(bezel.GrooveOuter, bezel.IsLight ? 0.62f : 0.88f));
        DrawInsetRing(draw, min, max, radius, wireInset + grooveGap, 1.35f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(bezel.GrooveInner, bezel.IsLight ? 0.68f : 0.92f));
        DrawInsetRing(draw, min, max, radius, wireInset + (3.0f * s), 3.4f * s,
            RingShaderKind.Solid, bezel, UiTheme.RgbU32(0x000000u, bezel.IsLight ? 0.05f : 0.22f));

        // 5. 香槟哑金各向异性高光嵌线
        DrawInsetRing(draw, min, max, radius, wireInset, wireThick, RingShaderKind.InlaidBrass, bezel);

        // 6. 最外沿精工冷钢倒角高光棱
        DrawInsetRing(draw, min, max, radius, 0.55f * s, 1.15f * s, RingShaderKind.OuterRim, bezel);
    }

    public static void DrawSoftDropShadow(
        ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding, float spread, int steps, float maxAlpha)
    {
        if (steps <= 0 || spread <= 0f || maxAlpha <= 0f)
        {
            return;
        }

        var yShift = new Vector2(0f, UiTheme.Scaled(2.5f));
        for (var i = 0; i < steps; i++)
        {
            var t = (i + 1f) / steps;
            var expand = t * spread;
            var falloff = 1f - t;
            var alpha = maxAlpha * (falloff * falloff + (0.28f / steps)) / steps * 2.1f;
            if (alpha <= 0.004f)
            {
                continue;
            }

            var pad = new Vector2(expand);
            draw.AddRectFilled(
                min - pad + yShift,
                max + pad + yShift,
                UiTheme.RgbU32(0x000000u, Math.Clamp(alpha, 0f, 0.85f)),
                rounding + (expand * 0.65f));
        }
    }

    private static void DrawOutsetRing(
        ImDrawListPtr draw,
        Vector2 baseMin,
        Vector2 baseMax,
        float baseRadius,
        float outset,
        float thickness,
        RingShaderKind shader,
        UiBezelPalette bezel,
        uint solidColor = 0)
    {
        var pad = new Vector2(outset);
        DrawMetallicRing(draw, baseMin - pad, baseMax + pad, baseRadius + outset, thickness, shader, bezel, solidColor);
    }

    private static void DrawInsetRing(
        ImDrawListPtr draw,
        Vector2 baseMin,
        Vector2 baseMax,
        float baseRadius,
        float inset,
        float thickness,
        RingShaderKind shader,
        UiBezelPalette bezel,
        uint solidColor = 0)
    {
        var pad = new Vector2(inset);
        var innerMin = baseMin + pad;
        var innerMax = baseMax - pad;
        if (innerMax.X - innerMin.X <= 4f || innerMax.Y - innerMin.Y <= 4f)
        {
            return;
        }

        DrawMetallicRing(draw, innerMin, innerMax, MathF.Max(2f, baseRadius - inset), thickness, shader, bezel, solidColor);
    }

    private static void DrawMetallicRing(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        float radius,
        float thickness,
        RingShaderKind shader,
        UiBezelPalette bezel,
        uint solidColor)
    {
        var width = max.X - min.X;
        var height = max.Y - min.Y;
        if (width <= 2f || height <= 2f || thickness <= 0.05f)
        {
            return;
        }

        Span<Vector2> points = stackalloc Vector2[PerimeterSampleCount];
        Span<Vector2> normals = stackalloc Vector2[PerimeterSampleCount];
        var count = SampleRoundedRectPerimeter(min, max, radius, points, normals);
        if (count < 4)
        {
            return;
        }

        const float aaFringe = 0.85f;
        var alphaScale = thickness < 1f ? thickness : 1f;
        var halfCore = MathF.Max(0f, (thickness - aaFringe) * 0.5f);
        var halfOuter = halfCore + aaFringe;

        var vtxCount = count * 4;
        var idxCount = count * 18;
        draw.PrimReserve(idxCount, vtxCount);
        var baseIdx = draw.VtxCurrentIdx;
        if (baseIdx + (uint)vtxCount > ushort.MaxValue)
        {
            draw.PrimUnreserve(idxCount, vtxCount);
            return;
        }

        var uv = ImGui.GetFontTexUvWhitePixel();
        var invW = 1f / width;
        var invH = 1f / height;

        for (var i = 0; i < count; i++)
        {
            var p = points[i];
            var n = normals[i];
            var u = Math.Clamp((p.X - min.X) * invW, 0f, 1f);
            var v = Math.Clamp((p.Y - min.Y) * invH, 0f, 1f);
            var col = EvaluateRingColor(shader, u, v, n, bezel, solidColor, alphaScale);
            var colTransparent = col & 0x00FFFFFFu;

            draw.PrimWriteVtx(p - (n * halfOuter), uv, colTransparent);
            draw.PrimWriteVtx(p - (n * halfCore), uv, col);
            draw.PrimWriteVtx(p + (n * halfCore), uv, col);
            draw.PrimWriteVtx(p + (n * halfOuter), uv, colTransparent);
        }

        for (var i = 0; i < count; i++)
        {
            var next = i + 1 < count ? i + 1 : 0;
            var a = (ushort)(baseIdx + (uint)(i * 4));
            var b = (ushort)(baseIdx + (uint)(next * 4));

            // 内侧抗锯齿羽化带
            WriteQuadIndices(draw, a, (ushort)(a + 1), (ushort)(b + 1), b);
            // 中央实体金属带
            WriteQuadIndices(draw, (ushort)(a + 1), (ushort)(a + 2), (ushort)(b + 2), (ushort)(b + 1));
            // 外侧抗锯齿羽化带
            WriteQuadIndices(draw, (ushort)(a + 2), (ushort)(a + 3), (ushort)(b + 3), (ushort)(b + 2));
        }
    }

    private static void DrawGradientRoundedRectFilled(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        float radius,
        uint colTL,
        uint colTR,
        uint colBR,
        uint colBL)
    {
        var width = max.X - min.X;
        var height = max.Y - min.Y;
        if (width <= 2f || height <= 2f)
        {
            return;
        }

        Span<Vector2> points = stackalloc Vector2[PerimeterSampleCount];
        Span<Vector2> normals = stackalloc Vector2[PerimeterSampleCount];
        var count = SampleRoundedRectPerimeter(min, max, radius, points, normals);
        if (count < 4)
        {
            return;
        }

        var vtxCount = count + 1;
        var idxCount = count * 3;
        draw.PrimReserve(idxCount, vtxCount);
        var baseIdx = draw.VtxCurrentIdx;
        if (baseIdx + (uint)vtxCount > ushort.MaxValue)
        {
            draw.PrimUnreserve(idxCount, vtxCount);
            return;
        }

        var uv = ImGui.GetFontTexUvWhitePixel();
        var cTL = ImGui.ColorConvertU32ToFloat4(colTL);
        var cTR = ImGui.ColorConvertU32ToFloat4(colTR);
        var cBR = ImGui.ColorConvertU32ToFloat4(colBR);
        var cBL = ImGui.ColorConvertU32ToFloat4(colBL);
        var center = (min + max) * 0.5f;
        var centerColor = ImGui.ColorConvertFloat4ToU32((cTL + cTR + cBR + cBL) * 0.25f);
        draw.PrimWriteVtx(center, uv, centerColor);

        var invW = 1f / width;
        var invH = 1f / height;
        for (var i = 0; i < count; i++)
        {
            var p = points[i];
            var u = Math.Clamp((p.X - min.X) * invW, 0f, 1f);
            var v = Math.Clamp((p.Y - min.Y) * invH, 0f, 1f);
            var top = Vector4.Lerp(cTL, cTR, u);
            var bottom = Vector4.Lerp(cBL, cBR, u);
            draw.PrimWriteVtx(p, uv, ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(top, bottom, v)));
        }

        var centerIdx = (ushort)baseIdx;
        for (var i = 0; i < count; i++)
        {
            var curr = (ushort)(baseIdx + 1u + (uint)i);
            var next = (ushort)(baseIdx + 1u + (uint)(i + 1 < count ? i + 1 : 0));
            draw.PrimWriteIdx(centerIdx);
            draw.PrimWriteIdx(curr);
            draw.PrimWriteIdx(next);
        }
    }

    private static void DrawFadingHorizontalLine(
        ImDrawListPtr draw, float x0, float x1, float y, float thickness, uint midHex, uint centerHex, float peakAlpha)
    {
        var midX = (x0 + x1) * 0.5f;
        var y0 = y - (thickness * 0.5f);
        var y1 = y + (thickness * 0.5f);
        var edgeClear = UiTheme.RgbU32(midHex, 0f);
        var centerBright = UiTheme.RgbU32(centerHex, peakAlpha);
        draw.AddRectFilledMultiColor(new Vector2(x0, y0), new Vector2(midX, y1), edgeClear, centerBright, centerBright, edgeClear);
        draw.AddRectFilledMultiColor(new Vector2(midX, y0), new Vector2(x1, y1), centerBright, edgeClear, edgeClear, centerBright);
    }

    private static int SampleRoundedRectPerimeter(
        Vector2 min, Vector2 max, float radius, Span<Vector2> points, Span<Vector2> normals)
    {
        var r = Math.Clamp(radius, 0f, MathF.Min(max.X - min.X, max.Y - min.Y) * 0.5f);
        var idx = 0;

        // 1. 上直边 (TL -> TR)
        var topStart = new Vector2(min.X + r, min.Y);
        var topEnd = new Vector2(max.X - r, min.Y);
        AppendStraightEdge(topStart, topEnd, new Vector2(0f, -1f), points, normals, ref idx);

        // 2. 右上圆角 (-pi/2 -> 0)
        AppendCornerArc(new Vector2(max.X - r, min.Y + r), r, -MathF.PI * 0.5f, 0f, points, normals, ref idx);

        // 3. 右直边 (TR -> BR)
        var rightStart = new Vector2(max.X, min.Y + r);
        var rightEnd = new Vector2(max.X, max.Y - r);
        AppendStraightEdge(rightStart, rightEnd, new Vector2(1f, 0f), points, normals, ref idx);

        // 4. 右下圆角 (0 -> pi/2)
        AppendCornerArc(new Vector2(max.X - r, max.Y - r), r, 0f, MathF.PI * 0.5f, points, normals, ref idx);

        // 5. 下直边 (BR -> BL)
        var bottomStart = new Vector2(max.X - r, max.Y);
        var bottomEnd = new Vector2(min.X + r, max.Y);
        AppendStraightEdge(bottomStart, bottomEnd, new Vector2(0f, 1f), points, normals, ref idx);

        // 6. 左下圆角 (pi/2 -> pi)
        AppendCornerArc(new Vector2(min.X + r, max.Y - r), r, MathF.PI * 0.5f, MathF.PI, points, normals, ref idx);

        // 7. 左直边 (BL -> TL)
        var leftStart = new Vector2(min.X, max.Y - r);
        var leftEnd = new Vector2(min.X, min.Y + r);
        AppendStraightEdge(leftStart, leftEnd, new Vector2(-1f, 0f), points, normals, ref idx);

        // 8. 左上圆角 (pi -> 3pi/2)
        AppendCornerArc(new Vector2(min.X + r, min.Y + r), r, MathF.PI, MathF.PI * 1.5f, points, normals, ref idx);

        return idx;
    }

    private static void AppendStraightEdge(
        Vector2 start, Vector2 end, Vector2 normal, Span<Vector2> points, Span<Vector2> normals, ref int idx)
    {
        for (var i = 0; i < StraightSegments; i++)
        {
            var t = (float)i / StraightSegments;
            points[idx] = Vector2.Lerp(start, end, t);
            normals[idx] = normal;
            idx++;
        }
    }

    private static void AppendCornerArc(
        Vector2 center, float radius, float startAngle, float endAngle, Span<Vector2> points, Span<Vector2> normals, ref int idx)
    {
        for (var i = 0; i < CornerSegments; i++)
        {
            var t = (float)i / CornerSegments;
            var angle = startAngle + ((endAngle - startAngle) * t);
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            points[idx] = center + (dir * radius);
            normals[idx] = dir;
            idx++;
        }
    }

    private static uint EvaluateRingColor(
        RingShaderKind shader, float u, float v, Vector2 normal, UiBezelPalette bezel, uint solidColor, float alphaScale)
    {
        return shader switch
        {
            RingShaderKind.Solid => ScaleAlpha(solidColor, alphaScale),
            RingShaderKind.OuterRim => EvaluateOuterRimColor(u, v, normal, bezel, alphaScale),
            RingShaderKind.CollarLip => EvaluateCollarColor(u, v, bezel, alphaScale),
            RingShaderKind.InlaidBrass => EvaluateBrassColor(u, v, normal, bezel, alphaScale),
            _ => solidColor,
        };
    }

    private static uint EvaluateOuterRimColor(float u, float v, Vector2 normal, UiBezelPalette bezel, float alphaScale)
    {
        // 顶左迎光、底右收敛的冷钢精工外棱
        var directional = Math.Clamp(((-normal.X * 0.42f) - (normal.Y * 0.78f)) * 0.5f + 0.52f, 0f, 1f);
        var diagonal = 1f - Math.Clamp((u * 0.45f) + (v * 0.55f), 0f, 1f);
        var t = Math.Clamp((directional * 0.65f) + (diagonal * 0.35f), 0f, 1f);
        return LerpRgbU32(bezel.RimDark, bezel.RimLight, t, 0.96f * alphaScale);
    }

    private static uint EvaluateCollarColor(float u, float v, UiBezelPalette bezel, float alphaScale)
    {
        // 左上微亮、右下深沉的哑光深岩外翻边
        var t = 1f - Math.Clamp((u * 0.48f) + (v * 0.52f), 0f, 1f);
        return LerpRgbU32(bezel.CollarDark, bezel.CollarLight, t, alphaScale);
    }

    private static uint EvaluateBrassColor(float u, float v, Vector2 normal, UiBezelPalette bezel, float alphaScale)
    {
        // 复刻 icon_c_emblem.png 香槟哑金流光：
        // - 顶边中段主高光（温暖象牙香槟色）
        // - 左上圆角柔和抬亮
        // - 左右中段拉丝青铜暗部
        // - 右下角温暖次级回弹高光
        var topBand = Math.Clamp(1f - (v * 5.0f), 0f, 1f);
        var duTop = (u - 0.50f) / 0.38f;
        var topSheen = topBand * MathF.Exp(-(duTop * duTop));

        var dxTL = u - 0.06f;
        var dyTL = v - 0.06f;
        var tlLift = MathF.Exp(-((dxTL * dxTL) + (dyTL * dyTL)) / 0.09f);

        var dxBR = u - 0.94f;
        var dyBR = v - 0.94f;
        var brBounce = MathF.Exp(-((dxBR * dxBR) + (dyBR * dyBR)) / 0.13f);

        var bottomRightSweep = Math.Clamp((v - 0.80f) * 5.0f, 0f, 1f) * Math.Clamp((u - 0.42f) / 0.55f, 0f, 1f);
        var sideMidDip = MathF.Sin(v * MathF.PI) * MathF.Abs(normal.X);
        var directional = Math.Clamp(((-normal.X * 0.30f) - (normal.Y * 0.55f)) * 0.5f + 0.50f, 0f, 1f);

        var metallic = 0.24f
            + (directional * 0.26f)
            + (topSheen * 0.54f)
            + (tlLift * 0.24f)
            + (brBounce * 0.52f)
            + (bottomRightSweep * 0.18f)
            - (sideMidDip * 0.24f);
        metallic = Math.Clamp(metallic, 0f, 1f);

        const float midStop = 0.52f;
        if (metallic <= midStop)
        {
            return LerpRgbU32(bezel.BrassShadow, bezel.BrassMid, metallic / midStop, 0.98f * alphaScale);
        }

        return LerpRgbU32(bezel.BrassMid, bezel.BrassHighlight, (metallic - midStop) / (1f - midStop), 0.98f * alphaScale);
    }

    private static uint LerpRgbU32(uint hexA, uint hexB, float t, float alpha)
    {
        var a = UiTheme.Rgb(hexA, alpha);
        var b = UiTheme.Rgb(hexB, alpha);
        return ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(a, b, Math.Clamp(t, 0f, 1f)));
    }

    private static uint ScaleAlpha(uint col, float scale)
    {
        if (scale >= 0.999f)
        {
            return col;
        }

        var v = ImGui.ColorConvertU32ToFloat4(col);
        v.W *= Math.Clamp(scale, 0f, 1f);
        return ImGui.ColorConvertFloat4ToU32(v);
    }

    private static void WriteQuadIndices(ImDrawListPtr draw, ushort i0, ushort i1, ushort i2, ushort i3)
    {
        draw.PrimWriteIdx(i0);
        draw.PrimWriteIdx(i1);
        draw.PrimWriteIdx(i2);
        draw.PrimWriteIdx(i0);
        draw.PrimWriteIdx(i2);
        draw.PrimWriteIdx(i3);
    }
}
