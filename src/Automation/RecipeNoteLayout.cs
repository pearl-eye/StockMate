using System;
using System.Collections.Generic;

namespace StockMate.Automation;

public enum RecipeNoteDockMode { Auto = 0, Left = 1, Right = 2, Below = 3, Above = 4, Free = 5, SummaryOnly = 6 }

public readonly record struct LayoutRect(float X, float Y, float Width, float Height)
{
    public bool Overlaps(LayoutRect other, float gap = 0f) =>
        X < other.X + other.Width + gap && other.X < X + Width + gap
        && Y < other.Y + other.Height + gap && other.Y < Y + Height + gap;
}

public readonly record struct RecipeDockPlacement(float X, float Y, float Width, float Height, bool IsCompactSummary);

public static class RecipeNoteLayout
{
    public static string GetDockModeLabel(RecipeNoteDockMode mode) => mode switch
    {
        RecipeNoteDockMode.Left => "左侧",
        RecipeNoteDockMode.Right => "右侧",
        RecipeNoteDockMode.Below => "下方",
        RecipeNoteDockMode.Above => "上方",
        RecipeNoteDockMode.Free => "自由拖动",
        RecipeNoteDockMode.SummaryOnly => "仅显示摘要",
        _ => "自动贴靠窗口边缘",
    };

    public static RecipeDockPlacement ComputePlacement(
        float screenW, float screenH, LayoutRect bookRect, float desiredW, float desiredH, float scale,
        RecipeNoteDockMode mode, bool reserveArtisanRight, IReadOnlyList<LayoutRect>? obstacles = null,
        float summaryW = 280f, float summaryH = 38f)
    {
        const float margin = 4;
        var maxW = Math.Max(0, screenW - 2 * margin);
        var maxH = Math.Max(0, screenH - 2 * margin);
        var gap = 8 * scale;
        var right = bookRect.X + bookRect.Width + gap;
        var bottom = bookRect.Y + bookRect.Height + gap;
        var width = Math.Clamp(desiredW, 0, maxW);
        var height = Math.Clamp(desiredH, 0, maxH);

        RecipeDockPlacement Fit(float x, float y, float w, float h, bool compact = false) =>
            new(Math.Clamp(x, margin, margin + (maxW - w)), Math.Clamp(y, margin, margin + (maxH - h)), w, h, compact);

        switch (mode)
        {
            case RecipeNoteDockMode.Left: return Fit(bookRect.X - width - gap, bookRect.Y, width, height);
            case RecipeNoteDockMode.Right:
            case RecipeNoteDockMode.Free: return Fit(right, bookRect.Y, width, height);
            case RecipeNoteDockMode.Below: return Fit(bookRect.X, bottom, width, height);
            case RecipeNoteDockMode.Above: return Fit(bookRect.X, bookRect.Y - height - gap, width, height);
        }

        var blocked = new List<LayoutRect> { bookRect };
        var anchor = new LayoutRect(right, bookRect.Y, 100 * scale, 100 * scale);
        if (obstacles != null)
        {
            foreach (var rect in obstacles)
            {
                blocked.Add(rect);
                if (rect.Overlaps(anchor))
                    reserveArtisanRight = false;
            }
        }

        if (reserveArtisanRight)
            blocked.Add(new(right, bookRect.Y, 480 * scale, 640 * scale));

        // Along each edge the closest legal position is either the anchor or an obstacle boundary.
        RecipeDockPlacement? Slide(bool vertical, float fixedAxis, float w, float h, bool compact)
        {
            var origin = vertical ? bookRect.Y : bookRect.X;
            var extent = vertical ? h : w;
            var limit = vertical ? maxH : maxW;
            RecipeDockPlacement? best = null;
            var distance = float.PositiveInfinity;
            void Test(float offset)
            {
                offset = Math.Clamp(offset, margin, margin + (limit - extent));
                var delta = Math.Abs(offset - origin);
                if (delta >= distance)
                    return;
                var rect = vertical ? new LayoutRect(fixedAxis, offset, w, h) : new LayoutRect(offset, fixedAxis, w, h);
                if (rect.X < margin || rect.Y < margin || rect.X + w > screenW - margin || rect.Y + h > screenH - margin)
                    return;
                foreach (var area in blocked)
                    if (area.Overlaps(rect))
                        return;
                best = new(rect.X, rect.Y, w, h, compact);
                distance = delta;
            }

            Test(origin);
            foreach (var area in blocked)
            {
                if (distance == 0)
                    break;
                var start = vertical ? area.Y : area.X;
                Test(start - extent - gap);
                Test(start + (vertical ? area.Height : area.Width) + gap);
            }
            return best;
        }

        RecipeDockPlacement? Find(float w, float h, bool compact) =>
            Slide(true, right, w, h, compact)
            ?? Slide(true, bookRect.X - w - gap, w, h, compact)
            ?? Slide(false, bottom, w, h, compact)
            ?? Slide(false, bookRect.Y - h - gap, w, h, compact);

        if (mode != RecipeNoteDockMode.SummaryOnly && desiredW <= maxW)
        {
            var minimum = Math.Min(desiredH, 260 * scale);
            if (height >= minimum && Find(width, height, false) is { } full)
                return full;
            if (height > minimum && Find(width, minimum, false) is { } shorter)
            {
                while (height - minimum > 1)
                {
                    var mid = (height + minimum) / 2;
                    if (Find(width, mid, false) is { } fit)
                    {
                        minimum = mid;
                        shorter = fit;
                    }
                    else
                        height = mid;
                }
                return shorter;
            }
        }

        var sw = Math.Clamp(summaryW, 0, maxW);
        var sh = Math.Clamp(summaryH, 0, maxH);
        return Find(sw, sh, true) ?? Fit(bookRect.X, bottom, sw, sh, true);
    }
}
