using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StockMate.Knowledge;

/// <summary>
/// 目录构建时排好同一匹配等级内的顺序。查询时每种匹配只保留可能进入结果的条目。
/// </summary>
internal sealed class CatalogSearchIndex(IReadOnlyList<CatalogItemEntry> items)
{
    private readonly CatalogItemEntry[] ordered = items
        .OrderByDescending(static item => item.ItemLevel)
        .ThenByDescending(static item => item.IsMaterialInScope)
        .ThenBy(static item => item.Name.Length)
        .ThenBy(static item => item.Name, StringComparer.CurrentCulture)
        .ToArray();

    public List<CatalogItemEntry> Search(string query, CatalogSearchCategory category, int maxResults = 250)
    {
        var limit = Math.Min(this.ordered.Length, Math.Max(1, maxResults));
        var term = (query ?? string.Empty).Trim();
        var result = new List<CatalogItemEntry>(Math.Min(limit, 250));
        if (term.Length == 0)
        {
            foreach (var item in this.ordered)
            {
                if (MatchesCategory(item, category))
                {
                    result.Add(item);
                    if (result.Count == limit)
                    {
                        break;
                    }
                }
            }

            return result;
        }

        uint.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var id);
        var tokens = term.Contains(' ')
            ? term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        var comparison = GetComparison(term);
        var matches = new List<CatalogItemEntry>?[6];
        foreach (var item in this.ordered)
        {
            if (!MatchesCategory(item, category))
            {
                continue;
            }

            var rank = GetMatchRank(item, term, id, tokens, comparison);
            if (rank >= 0)
            {
                var bucket = matches[rank] ??= [];
                if (bucket.Count < limit)
                {
                    bucket.Add(item);
                }
            }
        }

        foreach (var bucket in matches)
        {
            if (bucket is null)
            {
                continue;
            }

            foreach (var item in bucket)
            {
                result.Add(item);
                if (result.Count == limit)
                {
                    return result;
                }
            }
        }

        return result;
    }

    private static bool MatchesCategory(CatalogItemEntry item, CatalogSearchCategory category) => category switch
    {
        CatalogSearchCategory.CraftingMaterials => item.IsMaterialInScope,
        CatalogSearchCategory.Meals => item.IsMeal,
        CatalogSearchCategory.Medicines => item.IsMedicine,
        CatalogSearchCategory.CraftableGear => item.IsGear && item.IsCraftable,
        CatalogSearchCategory.CraftableOutputs => item.IsCraftable,
        _ => true,
    };

    private static StringComparison GetComparison(string term)
    {
        // 汉字、数字和空格没有大小写区别。
        foreach (var ch in term)
        {
            if (ch is not (>= '\u4e00' and <= '\u9fff' or >= '0' and <= '9' or ' '))
            {
                return StringComparison.OrdinalIgnoreCase;
            }
        }

        return StringComparison.Ordinal;
    }

    private static int GetMatchRank(CatalogItemEntry item, string term, uint id, string[] tokens, StringComparison comparison)
    {
        if (id > 0 && item.ItemId == id)
        {
            return 0;
        }

        var position = item.Name.IndexOf(term, comparison);
        if (position >= 0)
        {
            return position == 0 ? (item.Name.Length == term.Length ? 1 : 2) : 3;
        }

        if (tokens.Length >= 2)
        {
            foreach (var token in tokens)
            {
                if (!item.Name.Contains(token, comparison))
                {
                    return -1;
                }
            }

            return 4;
        }

        if (id > 0)
        {
            Span<char> digits = stackalloc char[10];
            if (item.ItemId.TryFormat(digits, out var count, provider: CultureInfo.InvariantCulture)
                && digits[..count].StartsWith(term, StringComparison.Ordinal))
            {
                return 5;
            }
        }

        return -1;
    }
}
