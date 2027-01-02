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
    /// 是否处于白名单永久保护状态（与 GroupIds 非空保持同步）：禁止勾选、npc商店售卖与丢弃，批量勾选与清理执行器均自动跳过。
    /// </summary>
    public bool IsProtected { get; set; }

    /// <summary>
    /// 所属白名单分组 ID 列表（多对多；非空即表示受永久保护，旧配置自动迁入 default 默认白名单）。
    /// </summary>
    public List<string> GroupIds { get; set; } = [];

    /// <summary>
    /// 人工覆盖结论：覆盖自动规则得出的获取难度结论，悬停提示中仍保留原自动结论对照。
    /// </summary>
    public ManualVerdictOverride VerdictOverride { get; set; } = ManualVerdictOverride.None;

    /// <summary>
    /// 可选个人备注（如“零式爆发药材料”“潜水艇修船用”）。
    /// </summary>
    public string Note { get; set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; set; }

    public bool IsEmpty =>
        !this.IsProtected
        && this.GroupIds.Count == 0
        && this.VerdictOverride == ManualVerdictOverride.None
        && string.IsNullOrWhiteSpace(this.Note);

    public ManualItemOverrideEntry Clone() => new()
    {
        ItemId = this.ItemId,
        IsProtected = this.IsProtected,
        GroupIds = [.. this.GroupIds],
        VerdictOverride = this.VerdictOverride,
        Note = this.Note,
        UpdatedAtUtc = this.UpdatedAtUtc,
    };
}

/// <summary>
/// 运行时个人白名单与人工覆盖管理器（纯 C#，便于自测与跨视图实时共享）。
/// </summary>
public sealed partial class ManualOverrideStore
{
    private readonly Dictionary<uint, ManualItemOverrideEntry> entries = [];
    private readonly RetainerOrganizationStore? organizationRules;
    private readonly Dictionary<string, int> groupCounts = new(StringComparer.Ordinal);
    private (long Revision, int Protected, int Marked) counts;

    public ManualOverrideStore(
        IEnumerable<ManualItemOverrideEntry>? initialEntries = null,
        IEnumerable<WhitelistGroupDefinition>? initialGroups = null,
        RetainerOrganizationStore? organizationRules = null)
    {
        this.organizationRules = organizationRules;
        this.LoadFrom(initialEntries, initialGroups);
    }

    // 所有分组、人工结论和备注变更都在更新记录后递增版本。订阅方自行核实有效保护。
    internal event Action? Changed;

    public long Revision
    {
        get;
        private set
        {
            field = value;
            this.Changed?.Invoke();
        }
    } = 1;

    public int Count => this.entries.Count;

    public int ProtectedCount => this.GetCounts().Protected;

    public int VerdictOverrideCount => this.GetCounts().Marked;

    private (long Revision, int Protected, int Marked) GetCounts()
    {
        if (this.counts.Revision == this.Revision)
        {
            return this.counts;
        }

        this.groupCounts.Clear();
        var protectedCount = 0;
        var markedCount = 0;
        foreach (var entry in this.entries.Values)
        {
            if (entry.VerdictOverride != ManualVerdictOverride.None)
            {
                markedCount++;
            }

            if (entry.IsProtected)
            {
                protectedCount++;
                foreach (var groupId in entry.GroupIds)
                {
                    this.groupCounts[groupId] = this.groupCounts.GetValueOrDefault(groupId) + 1;
                }
            }
        }

        this.counts = (this.Revision, protectedCount, markedCount);
        return this.counts;
    }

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
        return isProtected
            ? !this.IsProtected(itemId) && this.AddRangeToGroup([itemId]).Changed
            : this.RemoveProtectionRange([itemId]) > 0;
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

    public int RemoveProtectionRange(IEnumerable<uint> itemIds)
    {
        var changedCount = this.RemoveGroupMemberships(itemIds, null);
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

    // 分仓规则按物品一次检查所有分组，避免为每个分组复制整份白名单。
    internal IEnumerable<ManualItemOverrideEntry> EnumerateEntries() => this.entries.Values;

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

    public void LoadFrom(
        IEnumerable<ManualItemOverrideEntry>? source,
        IEnumerable<WhitelistGroupDefinition>? sourceGroups = null)
    {
        var (normEntries, normGroups) = NormalizeAll(source, sourceGroups);
        this.entries.Clear();
        this.groups.Clear();
        this.groups.AddRange(normGroups);
        foreach (var entry in normEntries)
        {
            this.entries[entry.ItemId] = entry;
        }

        this.Revision++;
    }

    public static List<ManualItemOverrideEntry> NormalizeEntries(
        IEnumerable<ManualItemOverrideEntry>? source,
        IReadOnlySet<string>? validGroupIds = null)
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

                var groupIds = new List<string>();
                foreach (var rawGroupId in raw.GroupIds ?? [])
                {
                    var gid = (rawGroupId ?? string.Empty).Trim();
                    if (gid.Length == 0
                        || (validGroupIds is not null && !validGroupIds.Contains(gid))
                        || groupIds.Contains(gid, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    groupIds.Add(gid);
                }

                // 兼容旧版保护标记。配置缺少有效分组时仍保留明确设置的保护。
                if (raw.IsProtected && groupIds.Count == 0)
                {
                    groupIds.Add(BuiltInWhitelistGroups.DefaultGroupId);
                }

                var isProtected = groupIds.Count > 0;
                var overrideVal = Enum.IsDefined(raw.VerdictOverride)
                    ? raw.VerdictOverride
                    : ManualVerdictOverride.None;
                if (isProtected && overrideVal == ManualVerdictOverride.ForceLowDifficulty)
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
                    IsProtected = isProtected,
                    GroupIds = groupIds,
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
/// 叠加个人白名单、特殊武器自动保护与人工覆盖后的最终判定结果，并在详细提示中保留原自动结论与来源依据。
/// </summary>
public readonly record struct AppliedManualResult(
    VerdictResult EffectiveVerdict,
    string CompactVerdictLabel,
    string DetailedTooltip,
    bool IsProtected,
    ManualVerdictOverride ManualVerdict,
    string ManualNote,
    bool IsAutoProtectedBySpecialWeapon = false);

public static class ManualOverrideEvaluator
{
    private static readonly VerdictResult Pending = new(RuleVerdict.PendingReview, null, [], [], []);

    // 保留手动标记供用户查看，配方与来源载入完成后才应用精简建议。
    public static AppliedManualResult PendingReview(ManualItemOverrideEntry? manual, bool autoProtectSpecialWeapon)
    {
        var isProtected = IsProtected(manual, autoProtectSpecialWeapon);
        return new AppliedManualResult(
            Pending,
            isProtected ? "[保护] 待确认" : "待确认",
            "材料用途和整理建议暂不可用。",
            isProtected,
            manual?.VerdictOverride ?? ManualVerdictOverride.None,
            manual?.Note ?? string.Empty,
            isProtected && manual?.IsProtected != true);
    }

    public static bool IsProtected(ManualItemOverrideEntry? manual, bool autoProtectSpecialWeapon) =>
        manual?.IsProtected == true
        || (autoProtectSpecialWeapon && manual?.VerdictOverride != ManualVerdictOverride.ForceLowDifficulty);

    public static VerdictResult ApplyVerdict(VerdictResult automatic, ManualVerdictOverride manualVerdict) =>
        manualVerdict switch
        {
            ManualVerdictOverride.ForceLowDifficulty => automatic with
            {
                Verdict = RuleVerdict.LowDifficulty,
                DifficultyScore = null,
            },
            ManualVerdictOverride.ForceHighDifficulty => automatic with { Verdict = RuleVerdict.HighDifficulty },
            _ => automatic,
        };

    public static AppliedManualResult Apply(
        ItemEvaluationResult autoEvaluation,
        ItemKnowledgeProfile profile,
        ManualItemOverrideEntry? manual,
        string displayName,
        bool autoProtectSpecialWeapons = false,
        IReadOnlyList<string>? specialWeaponLocations = null,
        bool includeTooltip = true)
    {
        var autoCompact = autoEvaluation.FormatCompactVerdictLabel(profile);
        var autoTooltip = includeTooltip ? autoEvaluation.FormatDetailedTooltip(profile, displayName) : string.Empty;

        var manualProtected = manual?.IsProtected == true;
        var manualVerdict = manual?.VerdictOverride ?? ManualVerdictOverride.None;
        var manualNote = manual?.Note ?? string.Empty;
        var effectiveProtected = IsProtected(manual, autoProtectSpecialWeapons && profile.IsSpecialWeapon);
        var autoProtected = !manualProtected && effectiveProtected;

        var hasManual = manual is not null && !manual.IsEmpty;
        if (!hasManual && !autoProtected && (specialWeaponLocations is null || specialWeaponLocations.Count == 0))
        {
            return new AppliedManualResult(
                autoEvaluation.Verdict,
                autoCompact,
                autoTooltip,
                false,
                ManualVerdictOverride.None,
                string.Empty,
                false);
        }

        var effectiveVerdict = ApplyVerdict(autoEvaluation.Verdict, manualVerdict);

        string compactLabel;
        if (manualProtected)
        {
            compactLabel = manualVerdict == ManualVerdictOverride.ForceHighDifficulty
                ? "[保护] 建议保留 · 手动设置"
                : $"[保护] {autoCompact}";
        }
        else if (autoProtected)
        {
            compactLabel = $"[保护] {autoCompact}";
        }
        else if (manualVerdict == ManualVerdictOverride.ForceLowDifficulty)
        {
            compactLabel = "可精简 · 手动设置";
        }
        else if (manualVerdict == ManualVerdictOverride.ForceHighDifficulty)
        {
            compactLabel = "建议保留 · 手动设置";
        }
        else if (!string.IsNullOrWhiteSpace(manualNote))
        {
            compactLabel = $"{autoCompact} · 已添加备注";
        }
        else
        {
            compactLabel = autoCompact;
        }

        if (!includeTooltip)
        {
            return new AppliedManualResult(
                effectiveVerdict, compactLabel, string.Empty, effectiveProtected, manualVerdict, manualNote, autoProtected);
        }

        var sb = new StringBuilder();
        if (autoProtected && profile.SpecialWeapon is { } sw)
        {
            sb.AppendLine("【特殊武器自动保护】");
            sb.Append("• 武器分类：").AppendLine(sw.FormatFullClassification());
            sb.AppendLine("• 受保护时无法在库存页勾选、npc商店售卖或丢弃。右键选择「强制可精简」可解除此物品的自动保护。");
        }

        if (specialWeaponLocations is { Count: > 0 })
        {
            sb.Append("• 存放位置：").AppendLine(string.Join("、", specialWeaponLocations));
        }

        if (hasManual)
        {
            sb.AppendLine("【个人白名单与手动设置】");
            if (manualProtected)
            {
                sb.AppendLine("• 已加入白名单，无法在库存页勾选、npc商店售卖或丢弃。");
            }

            if (manualVerdict == ManualVerdictOverride.ForceLowDifficulty)
            {
                sb.Append("• 手动设置：可精简（自动建议：").Append(autoCompact).AppendLine("）");
            }
            else if (manualVerdict == ManualVerdictOverride.ForceHighDifficulty)
            {
                sb.Append("• 手动设置：建议保留（自动建议：").Append(autoCompact).AppendLine("）");
            }

            if (!string.IsNullOrWhiteSpace(manualNote))
            {
                sb.Append("• 个人备注：").AppendLine(manualNote);
            }
        }

        if (sb.Length > 0)
        {
            sb.AppendLine("【自动判断依据】");
        }

        sb.Append(autoTooltip);

        return new AppliedManualResult(
            effectiveVerdict,
            compactLabel,
            sb.ToString().TrimEnd(),
            effectiveProtected,
            manualVerdict,
            manualNote,
            autoProtected);
    }

    public static string GetOverrideDisplayName(ManualVerdictOverride value) => value switch
    {
        ManualVerdictOverride.ForceLowDifficulty => "强制可精简",
        ManualVerdictOverride.ForceHighDifficulty => "强制建议保留",
        _ => "沿用自动规则",
    };
}
