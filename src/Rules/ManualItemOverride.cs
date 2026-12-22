using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using StockMate.Knowledge;

namespace StockMate.Rules;

/// <summary>
/// 针对单个物品的人工判定覆盖方向。
/// </summary>
public enum ManualVerdictOverride
{
    None = 0,
    ForceLowDifficulty = 1,
    ForceHighDifficulty = 2,
}

/// <summary>
/// 单个物品的个人白名单与人工覆盖持久化记录。
/// </summary>
public sealed class ManualItemOverrideEntry
{
    public uint ItemId { get; set; }

    /// <summary>
    /// 永久保护白名单：禁止勾选、卖店与丢弃，且一键全选 / 一键勾选【可精简】及批量执行器均硬拦截跳过。
    /// </summary>
    public bool IsProtected { get; set; }

    /// <summary>
    /// 人工覆盖结论：覆盖自动规则给出的“可精简 / 建议保留”，悬停仍同时展示原自动结论对照。
    /// </summary>
    public ManualVerdictOverride VerdictOverride { get; set; } = ManualVerdictOverride.None;

    /// <summary>
    /// 可选个人备注（如“零式爆发药材料”“潜水艇修船用”）。
    /// </summary>
    public string Note { get; set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; set; }

    public bool IsEmpty =>
        !this.IsProtected
        && this.VerdictOverride == ManualVerdictOverride.None
        && string.IsNullOrWhiteSpace(this.Note);

    public ManualItemOverrideEntry Clone() => new()
    {
        ItemId = this.ItemId,
        IsProtected = this.IsProtected,
        VerdictOverride = this.VerdictOverride,
        Note = this.Note,
        UpdatedAtUtc = this.UpdatedAtUtc,
    };
}

/// <summary>
/// 运行时个人白名单与人工覆盖管理器（纯 C#，便于自测与跨视图实时共享）。
/// </summary>
public sealed class ManualOverrideStore
{
    private readonly Dictionary<uint, ManualItemOverrideEntry> entries = [];

    public ManualOverrideStore(IEnumerable<ManualItemOverrideEntry>? initialEntries = null)
    {
        this.LoadFrom(initialEntries);
    }

    public long Revision { get; private set; } = 1;

    public int Count => this.entries.Count;

    public int ProtectedCount => this.entries.Values.Count(static e => e.IsProtected);

    public int VerdictOverrideCount => this.entries.Values.Count(static e => e.VerdictOverride != ManualVerdictOverride.None);

    public ManualItemOverrideEntry? Get(uint itemId)
    {
        return itemId > 0 && this.entries.TryGetValue(itemId, out var entry) ? entry : null;
    }

    public bool IsProtected(uint itemId)
    {
        return itemId > 0 && this.entries.TryGetValue(itemId, out var entry) && entry.IsProtected;
    }

    public ManualVerdictOverride GetVerdictOverride(uint itemId)
    {
        return itemId > 0 && this.entries.TryGetValue(itemId, out var entry)
            ? entry.VerdictOverride
            : ManualVerdictOverride.None;
    }

    public bool SetProtected(uint itemId, bool isProtected)
    {
        if (itemId == 0)
        {
            return false;
        }

        if (!this.entries.TryGetValue(itemId, out var entry))
        {
            if (!isProtected)
            {
                return false;
            }

            entry = new ManualItemOverrideEntry { ItemId = itemId };
            this.entries[itemId] = entry;
        }

        var nextOverride = isProtected && entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty
            ? ManualVerdictOverride.None
            : entry.VerdictOverride;

        if (entry.IsProtected == isProtected && entry.VerdictOverride == nextOverride)
        {
            return false;
        }

        entry.IsProtected = isProtected;
        entry.VerdictOverride = nextOverride;
        entry.UpdatedAtUtc = DateTime.UtcNow;
        this.CleanupIfEmpty(itemId, entry);
        this.Revision++;
        return true;
    }

    /// <summary>
    /// 设置人工覆盖结论。为避免矛盾与误解锁，已加入永久保护的物品拒绝直接设为 ForceLowDifficulty。
    /// </summary>
    public bool SetVerdictOverride(uint itemId, ManualVerdictOverride verdictOverride)
    {
        if (itemId == 0 || !Enum.IsDefined(verdictOverride))
        {
            return false;
        }

        if (this.entries.TryGetValue(itemId, out var existing))
        {
            if (existing.IsProtected && verdictOverride == ManualVerdictOverride.ForceLowDifficulty)
            {
                return false;
            }

            if (existing.VerdictOverride == verdictOverride)
            {
                return false;
            }

            existing.VerdictOverride = verdictOverride;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            this.CleanupIfEmpty(itemId, existing);
            this.Revision++;
            return true;
        }

        if (verdictOverride == ManualVerdictOverride.None)
        {
            return false;
        }

        this.entries[itemId] = new ManualItemOverrideEntry
        {
            ItemId = itemId,
            VerdictOverride = verdictOverride,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        this.Revision++;
        return true;
    }

    public bool SetNote(uint itemId, string? note)
    {
        if (itemId == 0)
        {
            return false;
        }

        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length > 120)
        {
            cleaned = cleaned[..120];
        }

        if (!this.entries.TryGetValue(itemId, out var entry))
        {
            if (cleaned.Length == 0)
            {
                return false;
            }

            this.entries[itemId] = new ManualItemOverrideEntry
            {
                ItemId = itemId,
                Note = cleaned,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            this.Revision++;
            return true;
        }

        if (string.Equals(entry.Note, cleaned, StringComparison.Ordinal))
        {
            return false;
        }

        entry.Note = cleaned;
        entry.UpdatedAtUtc = DateTime.UtcNow;
        this.CleanupIfEmpty(itemId, entry);
        this.Revision++;
        return true;
    }

    public bool Clear(uint itemId)
    {
        if (itemId == 0 || !this.entries.Remove(itemId))
        {
            return false;
        }

        this.Revision++;
        return true;
    }

    public int AddProtectedRange(IEnumerable<uint> itemIds)
    {
        return this.AddProtectedRangeWithNote(itemIds, null).NewlyProtectedCount;
    }

    /// <summary>
    /// 批量加入永久保护白名单并可选追加来源备注（如“预设：i770 宫廷爱人战职绿装”）。
    /// 不会覆盖已有自定义备注，仅在备注为空或尚未包含相同标签时温和追加。
    /// </summary>
    public (int NewlyProtectedCount, int AlreadyProtectedCount, int NotesUpdatedCount) AddProtectedRangeWithNote(
        IEnumerable<uint> itemIds,
        string? appendTagNote)
    {
        var cleanedTag = (appendTagNote ?? string.Empty).Trim();
        if (cleanedTag.Length > 64)
        {
            cleanedTag = cleanedTag[..64];
        }

        var newlyProtected = 0;
        var alreadyProtected = 0;
        var notesUpdated = 0;
        var anyMutated = false;
        var now = DateTime.UtcNow;
        var seen = new HashSet<uint>();

        foreach (var itemId in itemIds)
        {
            if (itemId == 0 || !seen.Add(itemId))
            {
                continue;
            }

            if (!this.entries.TryGetValue(itemId, out var entry))
            {
                this.entries[itemId] = new ManualItemOverrideEntry
                {
                    ItemId = itemId,
                    IsProtected = true,
                    Note = cleanedTag,
                    UpdatedAtUtc = now,
                };
                newlyProtected++;
                if (cleanedTag.Length > 0)
                {
                    notesUpdated++;
                }

                anyMutated = true;
                continue;
            }

            var entryChanged = false;
            var nextOverride = entry.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty
                ? ManualVerdictOverride.None
                : entry.VerdictOverride;
            if (!entry.IsProtected)
            {
                entry.IsProtected = true;
                newlyProtected++;
                entryChanged = true;
            }
            else
            {
                alreadyProtected++;
            }

            if (entry.VerdictOverride != nextOverride)
            {
                entry.VerdictOverride = nextOverride;
                entryChanged = true;
            }

            if (cleanedTag.Length > 0 && !entry.Note.Contains(cleanedTag, StringComparison.Ordinal))
            {
                var combined = string.IsNullOrWhiteSpace(entry.Note)
                    ? cleanedTag
                    : $"{entry.Note}；{cleanedTag}";
                if (combined.Length > 120)
                {
                    combined = combined[..120];
                }

                if (!string.Equals(entry.Note, combined, StringComparison.Ordinal))
                {
                    entry.Note = combined;
                    notesUpdated++;
                    entryChanged = true;
                }
            }

            if (entryChanged)
            {
                entry.UpdatedAtUtc = now;
                anyMutated = true;
            }
        }

        if (anyMutated)
        {
            this.Revision++;
        }

        return (newlyProtected, alreadyProtected, notesUpdated);
    }

    public int RemoveProtectionRange(IEnumerable<uint> itemIds)
    {
        var changedCount = 0;
        var now = DateTime.UtcNow;
        foreach (var itemId in itemIds)
        {
            if (itemId == 0 || !this.entries.TryGetValue(itemId, out var entry) || !entry.IsProtected)
            {
                continue;
            }

            entry.IsProtected = false;
            entry.UpdatedAtUtc = now;
            this.CleanupIfEmpty(itemId, entry);
            changedCount++;
        }

        if (changedCount > 0)
        {
            this.Revision++;
        }

        return changedCount;
    }

    public int ClearRange(IEnumerable<uint> itemIds)
    {
        var removedCount = 0;
        foreach (var itemId in itemIds)
        {
            if (itemId != 0 && this.entries.Remove(itemId))
            {
                removedCount++;
            }
        }

        if (removedCount > 0)
        {
            this.Revision++;
        }

        return removedCount;
    }

    public int ClearAllProtection()
    {
        return this.RemoveProtectionRange(this.entries.Keys.ToList());
    }

    public int ClearAll()
    {
        var count = this.entries.Count;
        if (count == 0)
        {
            return 0;
        }

        this.entries.Clear();
        this.Revision++;
        return count;
    }

    public IReadOnlyList<ManualItemOverrideEntry> GetAllEntries()
    {
        return this.entries.Values
            .OrderByDescending(static e => e.IsProtected)
            .ThenByDescending(static e => e.VerdictOverride != ManualVerdictOverride.None)
            .ThenBy(static e => e.ItemId)
            .Select(static e => e.Clone())
            .ToList();
    }

    public List<ManualItemOverrideEntry> ExportList()
    {
        return this.entries.Values
            .OrderBy(static e => e.ItemId)
            .Select(static e => e.Clone())
            .ToList();
    }

    public void LoadFrom(IEnumerable<ManualItemOverrideEntry>? source)
    {
        this.entries.Clear();
        foreach (var entry in NormalizeEntries(source))
        {
            this.entries[entry.ItemId] = entry;
        }

        this.Revision++;
    }

    public static List<ManualItemOverrideEntry> NormalizeEntries(IEnumerable<ManualItemOverrideEntry>? source)
    {
        var map = new Dictionary<uint, ManualItemOverrideEntry>();
        if (source is not null)
        {
            foreach (var raw in source)
            {
                if (raw is null || raw.ItemId == 0)
                {
                    continue;
                }

                var overrideVal = Enum.IsDefined(raw.VerdictOverride)
                    ? raw.VerdictOverride
                    : ManualVerdictOverride.None;
                if (raw.IsProtected && overrideVal == ManualVerdictOverride.ForceLowDifficulty)
                {
                    overrideVal = ManualVerdictOverride.None;
                }

                var note = (raw.Note ?? string.Empty).Trim();
                if (note.Length > 120)
                {
                    note = note[..120];
                }

                var normalized = new ManualItemOverrideEntry
                {
                    ItemId = raw.ItemId,
                    IsProtected = raw.IsProtected,
                    VerdictOverride = overrideVal,
                    Note = note,
                    UpdatedAtUtc = raw.UpdatedAtUtc == default ? DateTime.UtcNow : raw.UpdatedAtUtc,
                };

                if (!normalized.IsEmpty)
                {
                    map[normalized.ItemId] = normalized;
                }
            }
        }

        return map.Values.OrderBy(static e => e.ItemId).ToList();
    }

    private void CleanupIfEmpty(uint itemId, ManualItemOverrideEntry entry)
    {
        if (entry.IsEmpty)
        {
            this.entries.Remove(itemId);
        }
    }
}

/// <summary>
/// 将个人白名单与人工覆盖叠加到自动评估结果上，并同时保留原自动结论与证据对照。
/// </summary>
public readonly record struct AppliedManualResult(
    VerdictResult EffectiveVerdict,
    string CompactVerdictLabel,
    string DetailedTooltip,
    bool IsProtected,
    ManualVerdictOverride ManualVerdict,
    string ManualNote);

public static class ManualOverrideEvaluator
{
    public static AppliedManualResult Apply(
        ItemEvaluationResult autoEvaluation,
        ItemKnowledgeProfile profile,
        ManualItemOverrideEntry? manual,
        string displayName)
    {
        var autoCompact = autoEvaluation.FormatCompactVerdictLabel(profile);
        var autoTooltip = autoEvaluation.FormatDetailedTooltip(profile, displayName);

        if (manual is null || manual.IsEmpty)
        {
            return new AppliedManualResult(
                autoEvaluation.Verdict,
                autoCompact,
                autoTooltip,
                false,
                ManualVerdictOverride.None,
                string.Empty);
        }

        var effectiveVerdict = manual.VerdictOverride switch
        {
            ManualVerdictOverride.ForceLowDifficulty => new VerdictResult(
                RuleVerdict.LowDifficulty,
                null,
                autoEvaluation.Verdict.LowShortcutHits,
                autoEvaluation.Verdict.HighWeightedHits,
                autoEvaluation.Verdict.EasiestHighSources),
            ManualVerdictOverride.ForceHighDifficulty => new VerdictResult(
                RuleVerdict.HighDifficulty,
                autoEvaluation.Verdict.DifficultyScore,
                autoEvaluation.Verdict.LowShortcutHits,
                autoEvaluation.Verdict.HighWeightedHits,
                autoEvaluation.Verdict.EasiestHighSources),
            _ => autoEvaluation.Verdict,
        };

        string compactLabel;
        if (manual.IsProtected)
        {
            compactLabel = manual.VerdictOverride == ManualVerdictOverride.ForceHighDifficulty
                ? "[保护] 建议保留 · 人工"
                : $"[保护] {autoCompact}";
        }
        else if (manual.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty)
        {
            compactLabel = "可精简 · 人工覆盖";
        }
        else if (manual.VerdictOverride == ManualVerdictOverride.ForceHighDifficulty)
        {
            compactLabel = "建议保留 · 人工覆盖";
        }
        else
        {
            compactLabel = $"{autoCompact} · 有备注";
        }

        var sb = new StringBuilder();
        sb.AppendLine("【个人白名单与人工覆盖】");
        if (manual.IsProtected)
        {
            sb.AppendLine("• 永久保护：已锁定，禁止勾选、卖店与丢弃。");
        }

        if (manual.VerdictOverride == ManualVerdictOverride.ForceLowDifficulty)
        {
            sb.Append("• 人工结论：强制设为【可精简】（原自动结论：").Append(autoCompact).AppendLine("）");
        }
        else if (manual.VerdictOverride == ManualVerdictOverride.ForceHighDifficulty)
        {
            sb.Append("• 人工结论：强制设为【建议保留】（原自动结论：").Append(autoCompact).AppendLine("）");
        }

        if (!string.IsNullOrWhiteSpace(manual.Note))
        {
            sb.Append("• 个人备注：").AppendLine(manual.Note);
        }

        sb.AppendLine("——— 自动规则分析（对照） ———");
        sb.Append(autoTooltip);

        return new AppliedManualResult(
            effectiveVerdict,
            compactLabel,
            sb.ToString().TrimEnd(),
            manual.IsProtected,
            manual.VerdictOverride,
            manual.Note);
    }

    public static string GetOverrideDisplayName(ManualVerdictOverride value) => value switch
    {
        ManualVerdictOverride.ForceLowDifficulty => "强制可精简",
        ManualVerdictOverride.ForceHighDifficulty => "强制建议保留",
        _ => "沿用自动规则",
    };
}
