using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace StockMate.Knowledge;

internal static class KnowledgeCsv
{
    // 缺省文件可选。已提供的规则若读取失败，交由构建任务报告，防止发布缺少自定义来源的结果。
    public static Stream? OpenOptionalFile(string path)
    {
        try
        {
            return File.OpenRead(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    // 内置的副本、分解和补充说明均以物品编号开头，逐行解析时直接引用原文。
    public static bool TryReadItemFields(
        string line, out uint itemId, out ReadOnlySpan<char> second, out ReadOnlySpan<char> third,
        bool keepRemainder = false)
    {
        var text = line.AsSpan().Trim();
        Span<Range> columns = stackalloc Range[keepRemainder ? 3 : 4];
        itemId = 0;
        if (text.Split(columns, ',') < 3
            || !uint.TryParse(text[columns[0]], NumberStyles.Integer, CultureInfo.InvariantCulture, out itemId)
            || itemId == 0)
        {
            second = third = default;
            return false;
        }

        second = text[columns[1]];
        third = text[columns[2]];
        return true;
    }

    public static Dictionary<uint, string> ReadTimedFish(string configDirectory, CancellationToken token)
    {
        var result = new Dictionary<uint, string>();
        var path = Path.Combine(configDirectory, "timed-fish.csv");
        using var stream = OpenOptionalFile(path);
        if (stream is null)
        {
            return result;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var parts = trimmed.Split(',', 2);
            if (uint.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId) && itemId > 0)
            {
                var reason = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
                    ? parts[1].Trim()
                    : "限定时间或天气";
                result[itemId] = reason;
            }
        }

        return result;
    }

    public static Dictionary<uint, List<uint>> ReadPairs(Stream stream, CancellationToken token, bool allowZeroSecond = false)
    {
        var result = new Dictionary<uint, List<uint>>();
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var comma = trimmed.IndexOf(',');
            if (comma <= 0)
            {
                continue;
            }

            if (!uint.TryParse(trimmed.AsSpan(0, comma).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId)
                || !uint.TryParse(trimmed.AsSpan(comma + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bnpcId)
                || itemId == 0
                || (!allowZeroSecond && bnpcId == 0))
            {
                continue;
            }

            if (!result.TryGetValue(itemId, out var list))
            {
                list = [];
                result[itemId] = list;
            }

            if (!list.Contains(bnpcId))
            {
                list.Add(bnpcId);
            }
        }

        return result;
    }
}
