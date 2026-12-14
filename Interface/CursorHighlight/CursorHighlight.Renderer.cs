namespace OmniToolbox.TreePublic;

public sealed partial class CursorHighlight
{
    private void DrawHighlight
    (
        ImDrawListPtr drawList,
        Vector2       center,
        Vector4       color,
        float         scale,
        Vector2       viewportPosition,
        Vector2       viewportSize
    )
    {
        var radius = config.Radius * scale;
        var thickness = config.Thickness;

        switch (config.Style)
        {
            case HighlightStyle.Glow:
                DrawRadialGlow(drawList, center, radius, config.GlowSoftness, color);
                break;

            case HighlightStyle.Ring:
                DrawRing(drawList, center, radius, thickness, color);
                break;

            case HighlightStyle.Reticle:
                DrawReticle(drawList, center, radius, thickness, color);
                break;

            case HighlightStyle.Crosshair:
                DrawCrosshair(drawList, center, radius, thickness, color, viewportPosition, viewportSize);
                break;

            case HighlightStyle.Dot:
                DrawDot(drawList, center, radius, color);
                return;
        }

        if (config.ShowCenterDot)
        {
            var dotRadius = config.Style == HighlightStyle.Glow
                ? 2.8f
                : Math.Clamp(thickness * 1.15f, 2.5f, 4.5f);
            DrawDot(drawList, center, dotRadius, color, allowOutline: config.Style != HighlightStyle.Glow);
        }
    }

    private static void DrawRadialGlow
    (
        ImDrawListPtr drawList,
        Vector2       center,
        float         radius,
        float         softness,
        Vector4       color
    )
    {
        if (radius <= 0.5f || color.W <= 0.005f)
        {
            return;
        }

        var segments = Math.Clamp((int)MathF.Ceiling(radius * 1.6f), 32, 64);
        var rings = GlowRadialStops.Length;
        var vertexCount = 1 + rings * segments;
        var indexCount = segments * 3 + (rings - 1) * segments * 6;

        // 通过顶点色插值绘制径向渐变网格，避免同心圆叠加产生的色带与硬边。
        drawList.PrimReserve(indexCount, vertexCount);
        var baseIndex = drawList.VtxCurrentIdx;
        if (baseIndex + (uint)vertexCount > ushort.MaxValue)
        {
            drawList.PrimUnreserve(indexCount, vertexCount);
            return;
        }

        var whiteUV = ImGui.GetFontTexUvWhitePixel();
        var centerColor = PackColor(EvaluateGlowStop(0f, softness, color));
        drawList.PrimWriteVtx(center, whiteUV, centerColor);

        Span<Vector2> unitCircle = stackalloc Vector2[segments];
        var angleStep = MathF.Tau / segments;
        for (var seg = 0; seg < segments; seg++)
        {
            var angle = angleStep * seg;
            unitCircle[seg] = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }

        for (var ring = 0; ring < rings; ring++)
        {
            var t = GlowRadialStops[ring];
            var ringRadius = radius * t;
            var ringColor = PackColor(EvaluateGlowStop(t, softness, color));
            for (var seg = 0; seg < segments; seg++)
            {
                drawList.PrimWriteVtx(center + unitCircle[seg] * ringRadius, whiteUV, ringColor);
            }
        }

        var centerVertex = (ushort)baseIndex;
        var firstRingBase = baseIndex + 1u;
        for (var seg = 0; seg < segments; seg++)
        {
            var next = (seg + 1) % segments;
            drawList.PrimWriteIdx(centerVertex);
            drawList.PrimWriteIdx((ushort)(firstRingBase + (uint)seg));
            drawList.PrimWriteIdx((ushort)(firstRingBase + (uint)next));
        }

        for (var ring = 0; ring < rings - 1; ring++)
        {
            var innerBase = baseIndex + 1u + (uint)(ring * segments);
            var outerBase = innerBase + (uint)segments;
            for (var seg = 0; seg < segments; seg++)
            {
                var next = (seg + 1) % segments;
                var innerA = (ushort)(innerBase + (uint)seg);
                var innerB = (ushort)(innerBase + (uint)next);
                var outerA = (ushort)(outerBase + (uint)seg);
                var outerB = (ushort)(outerBase + (uint)next);

                drawList.PrimWriteIdx(innerA);
                drawList.PrimWriteIdx(outerA);
                drawList.PrimWriteIdx(outerB);
                drawList.PrimWriteIdx(innerA);
                drawList.PrimWriteIdx(outerB);
                drawList.PrimWriteIdx(innerB);
            }
        }
    }

    internal static Vector4 EvaluateGlowStop
    (
        float   normalizedRadius,
        float   softness,
        Vector4 baseColor
    )
    {
        var t = Math.Clamp(normalizedRadius, 0f, 1f);
        var normalizedSoftness = Math.Clamp((softness - 0.20f) / 0.80f, 0f, 1f);
        var falloffPower = 5.2f - normalizedSoftness * 4.4f;
        var window = 1f - t * t;
        var falloff = MathF.Exp(-falloffPower * t * t) * window * window;
        var alpha = Math.Clamp(baseColor.W * falloff, 0f, 1f);

        // 中心略向纯白提亮以模拟光源泛光，外圈保留主色 RGB 仅衰减 Alpha 避免浅色背景出现灰边。
        var coreLift = 0.52f * MathF.Exp(-11f * t * t) * (1f - t);
        var red = baseColor.X + (1f - baseColor.X) * coreLift;
        var green = baseColor.Y + (1f - baseColor.Y) * coreLift;
        var blue = baseColor.Z + (1f - baseColor.Z) * coreLift;
        return new Vector4(red, green, blue, alpha);
    }

    private void DrawRing
    (
        ImDrawListPtr drawList,
        Vector2       center,
        float         radius,
        float         thickness,
        Vector4       color
    )
    {
        var segments = CircleSegments(radius);
        if (config.ShowOutline)
        {
            drawList.AddCircle(center, radius, PackOutlineColor(color.W), segments, thickness + OUTLINE_EXTRA_WIDTH);
        }

        drawList.AddCircle(center, radius, PackColor(color), segments, thickness);
    }

    private void DrawReticle
    (
        ImDrawListPtr drawList,
        Vector2       center,
        float         radius,
        float         thickness,
        Vector4       color
    )
    {
        DrawRing(drawList, center, radius, thickness, color);

        var inner = radius + thickness * 0.4f;
        var outer = inner + MathF.Max(5f, radius * 0.35f);
        DrawLine(drawList, new(center.X - outer, center.Y), new(center.X - inner, center.Y), thickness, color);
        DrawLine(drawList, new(center.X + inner, center.Y), new(center.X + outer, center.Y), thickness, color);
        DrawLine(drawList, new(center.X, center.Y - outer), new(center.X, center.Y - inner), thickness, color);
        DrawLine(drawList, new(center.X, center.Y + inner), new(center.X, center.Y + outer), thickness, color);
    }

    private void DrawCrosshair
    (
        ImDrawListPtr drawList,
        Vector2       center,
        float         armLength,
        float         thickness,
        Vector4       color,
        Vector2       viewportPosition,
        Vector2       viewportSize
    )
    {
        var gap = MathF.Max(6f, thickness * 2.5f);
        var minX = config.FullScreenCrosshair ? viewportPosition.X : center.X - gap - armLength;
        var maxX = config.FullScreenCrosshair ? viewportPosition.X + viewportSize.X : center.X + gap + armLength;
        var minY = config.FullScreenCrosshair ? viewportPosition.Y : center.Y - gap - armLength;
        var maxY = config.FullScreenCrosshair ? viewportPosition.Y + viewportSize.Y : center.Y + gap + armLength;

        DrawLine(drawList, new(minX, center.Y), new(center.X - gap, center.Y), thickness, color);
        DrawLine(drawList, new(center.X + gap, center.Y), new(maxX, center.Y), thickness, color);
        DrawLine(drawList, new(center.X, minY), new(center.X, center.Y - gap), thickness, color);
        DrawLine(drawList, new(center.X, center.Y + gap), new(center.X, maxY), thickness, color);
    }

    private void DrawLine
    (
        ImDrawListPtr drawList,
        Vector2       start,
        Vector2       end,
        float         thickness,
        Vector4       color
    )
    {
        if (Vector2.DistanceSquared(start, end) <= 1f)
        {
            return;
        }

        if (config.ShowOutline)
        {
            drawList.AddLine(start, end, PackOutlineColor(color.W), thickness + OUTLINE_EXTRA_WIDTH);
        }

        drawList.AddLine(start, end, PackColor(color), thickness);
    }

    private void DrawDot
    (
        ImDrawListPtr drawList,
        Vector2       center,
        float         radius,
        Vector4       color,
        bool          allowOutline = true
    )
    {
        var segments = CircleSegments(radius);
        if (allowOutline && config.ShowOutline)
        {
            drawList.AddCircleFilled(center, radius + OUTLINE_DOT_EXTRA, PackOutlineColor(color.W), segments);
        }

        drawList.AddCircleFilled(center, radius, PackColor(color), segments);
    }

    private static void DrawAnchorDot
    (
        ImDrawListPtr drawList,
        Vector2       center,
        Vector4       color
    )
    {
        drawList.AddCircleFilled(center, ANCHOR_DOT_RADIUS + OUTLINE_DOT_EXTRA, PackOutlineColor(color.W), 20);
        drawList.AddCircleFilled(center, ANCHOR_DOT_RADIUS, PackColor(color), 20);
    }

    private static int CircleSegments(float radius) => Math.Clamp((int)MathF.Ceiling(radius * 2.2f), 20, 64);

    private static uint PackColor(Vector4 color) => PackColor(color, color.W);

    private static uint PackColor
    (
        Vector4 color,
        float   alpha
    )
    {
        var r = (uint)Math.Clamp((int)MathF.Round(color.X * 255f), 0, 255);
        var g = (uint)Math.Clamp((int)MathF.Round(color.Y * 255f), 0, 255);
        var b = (uint)Math.Clamp((int)MathF.Round(color.Z * 255f), 0, 255);
        var a = (uint)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        return r | (g << 8) | (b << 16) | (a << 24);
    }

    private static uint PackOutlineColor(float alpha) =>
        PackColor(Vector4.Zero, Math.Clamp(alpha * OUTLINE_ALPHA_SCALE, 0f, 1f));

    private static readonly float[] GlowRadialStops = [0.10f, 0.22f, 0.36f, 0.50f, 0.64f, 0.78f, 0.90f, 1.00f];

    private const float OUTLINE_EXTRA_WIDTH = 2.0f;
    private const float OUTLINE_DOT_EXTRA   = 1.4f;
    private const float OUTLINE_ALPHA_SCALE = 0.62f;
    private const float ANCHOR_DOT_RADIUS   = 4.0f;
}
