using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using StockMate.Automation;

namespace StockMate.Presentation;

public enum BellQuickBarDockMode { Auto = 0, Left = 1, Right = 2, Free = 3 }

public sealed record BellQuickBarSettings
{
    public BellQuickBarDockMode Mode { get; init; } = BellQuickBarDockMode.Auto;
    public float X { get; init; } = -1f;
    public float Y { get; init; } = -1f;
    internal Vector2 Position => new(this.X, this.Y);

    internal BellQuickBarSettings Normalize()
    {
        var settings = Enum.IsDefined(this.Mode) ? this : this with { Mode = BellQuickBarDockMode.Auto };
        return BellQuickBarLayout.HasPosition(settings.Position) ? settings : settings.ResetPosition();
    }

    internal BellQuickBarSettings ResetPosition() => this with { X = -1, Y = -1 };

    internal BellQuickBarSettings Moved(Vector2 point, Vector2 size, Vector2 screen)
    {
        if (this.Mode != BellQuickBarDockMode.Free || !float.IsFinite(point.X) || !float.IsFinite(point.Y))
            return this;
        var position = BellQuickBarLayout.Clamp(point, size, screen);
        return this with { X = position.X, Y = position.Y };
    }
}

internal readonly record struct BellQuickBarPlacement(Vector2 Position, Vector2 Size, bool Horizontal);

internal static class BellQuickBarLayout
{
    private const float Margin = 8f;

    internal static bool IsObstacle(LayoutRect rect, Vector2 screen) =>
        float.IsFinite(rect.X + rect.Y + rect.Width + rect.Height)
        && rect.Width >= 24 && rect.Height >= 12
        && (rect.Width < screen.X * 0.98f || rect.Height < screen.Y * 0.98f)
        && rect.Overlaps(new(0, 0, screen.X, screen.Y));

    internal static Vector2 Clamp(Vector2 point, Vector2 size, Vector2 screen)
    {
        var limit = Vector2.Max(Vector2.Zero, screen - size);
        var padding = Vector2.Min(new Vector2(Margin), limit * 0.5f);
        return Vector2.Clamp(point, padding, limit - padding);
    }

    internal static bool HasPosition(Vector2 position) =>
        float.IsFinite(position.X) && float.IsFinite(position.Y) && position.X >= 0 && position.Y >= 0;

    internal static float RowWidth(float listWidth, float minimum, float screenWidth) =>
        MathF.Max(minimum, MathF.Min(listWidth, screenWidth - 2 * Margin));

    internal static BellQuickBarPlacement Resolve(LayoutRect host, Vector2 column, Vector2 row, Vector2 screen,
        BellQuickBarDockMode mode, Vector2 saved, IReadOnlyList<LayoutRect> obstacles, float gap = 2f)
    {
        if (mode == BellQuickBarDockMode.Free && HasPosition(saved))
            return new(Clamp(saved, column, screen), column, false);

        var right = new BellQuickBarPlacement(Clamp(new(host.X + host.Width + gap, host.Y), column, screen), column, false);
        var left = new BellQuickBarPlacement(Clamp(new(host.X - column.X - gap, host.Y), column, screen), column, false);
        if (mode == BellQuickBarDockMode.Left)
            return left;
        if (mode == BellQuickBarDockMode.Right)
            return right;

        // 侧边和上下分别按实际尺寸检查，切换方向时不依赖上一帧的窗口大小。
        var horizontal = mode == BellQuickBarDockMode.Auto && row.X > 0 && row.Y > 0
            && row.X <= screen.X && row.Y <= screen.Y;
        var size = horizontal ? row : column;
        var x = horizontal ? host.X + (host.Width - row.X) / 2 : host.X;
        ReadOnlySpan<BellQuickBarPlacement> anchors =
        [
            right, left,
            new(Clamp(new(x, host.Y + host.Height + gap), size, screen), size, horizontal),
            new(Clamp(new(x, host.Y - size.Y - gap), size, screen), size, horizontal),
        ];
        var best = right;
        var leastOverlap = float.PositiveInfinity;
        foreach (var candidate in anchors)
        {
            var rect = new LayoutRect(candidate.Position.X, candidate.Position.Y, candidate.Size.X, candidate.Size.Y);
            var overlap = Area(rect, host);
            for (var i = 0; i < obstacles.Count && overlap < leastOverlap; i++)
                overlap += Area(rect, obstacles[i]);
            if (overlap == 0)
                return candidate;
            if (overlap < leastOverlap)
            {
                best = candidate;
                leastOverlap = overlap;
            }
        }

        return FindAlternative(host, column, horizontal ? row : default, screen, obstacles, gap) ?? best;
    }

    private static BellQuickBarPlacement? FindAlternative(LayoutRect host, Vector2 column, Vector2 row,
        Vector2 screen, IReadOnlyList<LayoutRect> obstacles, float gap)
    {
        if (row != default)
        {
            // 延伸列表的边界，将竖栏限制在左右，横条限制在上下。
            if (Find(column, host with { Y = 0, Height = screen.Y }) is { } side)
                return new(side, column, false);
            if (Find(row, host with { X = 0, Width = screen.X }) is { } strip)
                return new(strip, row, true);
        }

        // 横条放不下时，仍可利用较窄的空位。
        return Find(column, host) is { } remaining ? new(remaining, column, false) : null;

        Vector2? Find(Vector2 size, LayoutRect blocked)
        {
            var windows = obstacles.Append(blocked).OrderBy(rect => rect.Y).ToArray();
            var target = new Vector2(host.X + (host.Width - size.X) / 2, host.Y);
            return FindSpace(windows, target, size, screen, gap) ?? FindSpace(windows, target, size, screen, 0);
        }
    }

    private static Vector2? FindSpace(LayoutRect[] windows, Vector2 target, Vector2 size, Vector2 screen, float gap)
    {
        var min = Clamp(Vector2.Zero, size, screen);
        var max = Clamp(screen, size, screen);
        var nearest = float.PositiveInfinity;
        Vector2? best = null;
        ScanColumn(Math.Clamp(target.X, min.X, max.X));
        ScanColumn(min.X);
        ScanColumn(max.X);
        foreach (var window in windows)
        {
            ScanColumn(window.X + window.Width + gap);
            ScanColumn(window.X - size.X - gap);
        }
        return best;

        // 横向挪到窗口边缘或屏幕边界后，只需按从上到下的顺序检查一次。
        void ScanColumn(float x)
        {
            if (x < min.X || x > max.X)
                return;
            var top = min.Y;
            foreach (var window in windows)
            {
                if (x >= window.X + window.Width + gap || x + size.X + gap <= window.X)
                    continue;
                Consider(x, top, MathF.Min(max.Y, window.Y - size.Y - gap));
                top = MathF.Max(top, window.Y + window.Height + gap);
                if (top > max.Y)
                    return;
            }
            Consider(x, top, max.Y);
        }

        void Consider(float x, float top, float bottom)
        {
            if (top > bottom)
                return;
            var point = new Vector2(x, Math.Clamp(target.Y, top, bottom));
            var distance = Vector2.DistanceSquared(point, target);
            if (distance >= nearest)
                return;
            nearest = distance;
            best = point;
        }
    }

    private static float Area(LayoutRect a, LayoutRect b)
    {
        if (!a.Overlaps(b))
            return 0;
        var width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return width * height;
    }
}
