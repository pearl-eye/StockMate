using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Knowledge;

namespace StockMate.Rules;

/// <summary>
/// 版本块匹配口径：仅限该版本新增材料 vs 含跨版本复用老材料。
/// </summary>
public enum ExpansionMatchMode
{
    /// <summary>
    /// 仅该版本新增材料（按材料最低直接配方用途等级判定，例如 7.x 仅匹配 91~100 级才开始使用的 7.0 新材）。
    /// </summary>
    IntroducedInBand = 0,

    /// <summary>
    /// 含跨版本复用材料（按最高直接配方用途等级判定，只要 7.x 配方用到即匹配）。
    /// </summary>
    MaxUsageInBand = 1,
}

/// <summary>
/// 制作材料所属的游戏物品大类分组（对应 ItemUICategory）。
/// </summary>
public enum MaterialCategoryGroup
{
    MetalStone = 1,
    Lumber = 2,
    ClothLeather = 3,
    BoneAlchemy = 4,
    IngredientSeafood = 5,
    PartsOther = 6,
}

public enum OrganizationVerdictFilter
{
    Any = 0,
    LowDifficultyOnly = 1,
    HighDifficultyOnly = 2,
    PriorityKeepOnly = 3,
    KeepAndPriorityOnly = 4,
}

/// <summary>
/// 单条雇员分仓规则：由多个积木条件块组成（不同维度 AND，同维度多选 OR），并可拖入一名或多名雇员组成容量池。
/// </summary>
public sealed class RetainerOrganizationRule
{
    internal static string NewRuleId() => Guid.NewGuid().ToString("N")[..12];

    public string RuleId { get; set; } = NewRuleId();

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 拖入该规则下的雇员匿名标识列表（按优先顺序排列；满仓时自动顺延至下一名雇员）。
    /// </summary>
    public List<string> AssignedRetainerKeys { get; set; } = [];

    public List<UsageExpansionBand> ExpansionBands { get; set; } = [];

    public ExpansionMatchMode ExpansionMode { get; set; } = ExpansionMatchMode.IntroducedInBand;

    public List<AcquisitionSourceType> Sources { get; set; } = [];

    public List<MaterialCategoryGroup> MaterialCategories { get; set; } = [];

    public bool RequireWhitelisted { get; set; }

    public bool RequireMasterOrExpert { get; set; }

    public OrganizationVerdictFilter VerdictFilter { get; set; } = OrganizationVerdictFilter.Any;

    public double? MinDifficultyScore { get; set; }

    public double? MaxDifficultyScore { get; set; }

    public string WhitelistNoteKeyword { get; set; } = string.Empty;

    public bool HasAnyCondition =>
        this.ExpansionBands.Count > 0
        || this.Sources.Count > 0
        || this.MaterialCategories.Count > 0
        || this.RequireWhitelisted
        || this.RequireMasterOrExpert
        || this.VerdictFilter != OrganizationVerdictFilter.Any
        || this.MinDifficultyScore.HasValue || this.MaxDifficultyScore.HasValue
        || !string.IsNullOrWhiteSpace(this.WhitelistNoteKeyword);

    public bool MatchesDifficulty(RuleVerdict verdict, double? score)
    {
        if ((this.MinDifficultyScore.HasValue || this.MaxDifficultyScore.HasValue)
            && (score is not double value || !double.IsFinite(value) || value <= 0
                || value < this.MinDifficultyScore || value > this.MaxDifficultyScore))
        {
            return false;
        }

        return this.VerdictFilter switch
        {
            OrganizationVerdictFilter.Any => true,
            OrganizationVerdictFilter.LowDifficultyOnly => verdict == RuleVerdict.LowDifficulty,
            OrganizationVerdictFilter.HighDifficultyOnly => verdict == RuleVerdict.HighDifficulty,
            OrganizationVerdictFilter.PriorityKeepOnly => verdict == RuleVerdict.PriorityKeep,
            OrganizationVerdictFilter.KeepAndPriorityOnly => verdict is RuleVerdict.HighDifficulty or RuleVerdict.PriorityKeep,
            _ => false,
        };
    }

    public string GetEffectiveTitle()
    {
        var trimmed = (this.Name ?? string.Empty).Trim();
        return trimmed.Length > 0 ? trimmed : this.FormatConditionSummary();
    }

    public string FormatConditionSummary()
    {
        var blocks = new List<string>();

        if (this.ExpansionBands.Count > 0)
        {
            var bands = string.Join(
                "、",
                this.ExpansionBands
                    .Distinct()
                    .OrderByDescending(static b => (int)b)
                    .Select(MaterialUsageSummary.GetExpansionShortLabel));
            var suffix = this.ExpansionMode == ExpansionMatchMode.IntroducedInBand ? "新增材料" : "使用的材料（含旧版本材料）";
            blocks.Add($"{bands} {suffix}");
        }

        if (this.Sources.Count > 0)
        {
            var srcText = string.Join(
                "、",
                this.Sources
                    .Distinct()
                    .Select(RulePolicy.GetDisplayName));
            blocks.Add(srcText);
        }

        if (this.MaterialCategories.Count > 0)
        {
            var catText = string.Join(
                "、",
                this.MaterialCategories
                    .Distinct()
                    .Select(GetMaterialCategoryDisplayName));
            blocks.Add(catText);
        }

        if (this.RequireWhitelisted)
        {
            blocks.Add("白名单");
        }

        if (this.RequireMasterOrExpert)
        {
            blocks.Add("秘籍或高难度配方");
        }

        if (this.VerdictFilter == OrganizationVerdictFilter.LowDifficultyOnly)
        {
            blocks.Add("可精简");
        }
        else if (this.VerdictFilter == OrganizationVerdictFilter.HighDifficultyOnly)
        {
            blocks.Add("建议保留");
        }
        else if (this.VerdictFilter == OrganizationVerdictFilter.PriorityKeepOnly)
        {
            blocks.Add("优先保留");
        }
        else if (this.VerdictFilter == OrganizationVerdictFilter.KeepAndPriorityOnly)
        {
            blocks.Add("建议保留及优先保留");
        }

        if (this.MinDifficultyScore is double min)
        {
            blocks.Add($"获取难度 ≥ {min}");
        }

        if (this.MaxDifficultyScore is double max)
        {
            blocks.Add($"获取难度 ≤ {max}");
        }

        if (!string.IsNullOrWhiteSpace(this.WhitelistNoteKeyword))
        {
            blocks.Add($"备注包含“{this.WhitelistNoteKeyword.Trim()}”");
        }

        return blocks.Count > 0 ? string.Join("，", blocks) : "其余所有制作材料";
    }

    public RetainerOrganizationRule Clone() => new()
    {
        RuleId = this.RuleId,
        Name = this.Name,
        Enabled = this.Enabled,
        AssignedRetainerKeys = [.. this.AssignedRetainerKeys],
        ExpansionBands = [.. this.ExpansionBands],
        ExpansionMode = this.ExpansionMode,
        Sources = [.. this.Sources],
        MaterialCategories = [.. this.MaterialCategories],
        RequireWhitelisted = this.RequireWhitelisted,
        RequireMasterOrExpert = this.RequireMasterOrExpert,
        VerdictFilter = this.VerdictFilter,
        MinDifficultyScore = this.MinDifficultyScore,
        MaxDifficultyScore = this.MaxDifficultyScore,
        WhitelistNoteKeyword = this.WhitelistNoteKeyword,
    };

    public static MaterialCategoryGroup ClassifyUiCategory(uint uiCategoryId) => uiCategoryId switch
    {
        48u or 49u => MaterialCategoryGroup.MetalStone,
        50u => MaterialCategoryGroup.Lumber,
        51u or 52u => MaterialCategoryGroup.ClothLeather,
        53u or 54u => MaterialCategoryGroup.BoneAlchemy,
        45u or 47u => MaterialCategoryGroup.IngredientSeafood,
        _ => MaterialCategoryGroup.PartsOther,
    };

    public static string GetMaterialCategoryDisplayName(MaterialCategoryGroup group) => group switch
    {
        MaterialCategoryGroup.MetalStone => "金属与石材",
        MaterialCategoryGroup.Lumber => "木材",
        MaterialCategoryGroup.ClothLeather => "布料与皮革",
        MaterialCategoryGroup.BoneAlchemy => "骨材与炼金材料",
        MaterialCategoryGroup.IngredientSeafood => "食材与水产",
        MaterialCategoryGroup.PartsOther => "部件与杂项",
        _ => "其他",
    };

    internal static List<string> TakeUnassignedKeys(IEnumerable<string> keys, HashSet<string> usedRetainerKeys) =>
        keys.Where(key => !string.IsNullOrWhiteSpace(key) && usedRetainerKeys.Add(key)).ToList();

    private static string NormalizeText(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.Length > 48 ? text[..48] : text;
    }

    public static RetainerOrganizationRule Normalize(RetainerOrganizationRule raw, HashSet<string> usedRetainerKeys)
    {
        var id = string.IsNullOrWhiteSpace(raw.RuleId) ? NewRuleId() : raw.RuleId.Trim();
        var name = NormalizeText(raw.Name);
        var noteKw = NormalizeText(raw.WhitelistNoteKeyword);
        var retainers = TakeUnassignedKeys(
            (raw.AssignedRetainerKeys ?? []).Select(static key => key?.Trim() ?? string.Empty),
            usedRetainerKeys);

        static double? Bound(double? value) =>
            value is double score && double.IsFinite(score) && score >= 0 ? score : null;

        var min = Bound(raw.MinDifficultyScore);
        var max = Bound(raw.MaxDifficultyScore);
        if (min > max)
        {
            (min, max) = (max, min);
        }

        return new RetainerOrganizationRule
        {
            RuleId = id,
            Name = name,
            Enabled = raw.Enabled,
            AssignedRetainerKeys = retainers,
            ExpansionBands = (raw.ExpansionBands ?? [])
                .Where(static b => b != UsageExpansionBand.None && Enum.IsDefined(b))
                .Distinct()
                .ToList(),
            ExpansionMode = Enum.IsDefined(raw.ExpansionMode) ? raw.ExpansionMode : ExpansionMatchMode.IntroducedInBand,
            Sources = (raw.Sources ?? [])
                .Where(static s => Enum.IsDefined(s))
                .Distinct()
                .ToList(),
            MaterialCategories = (raw.MaterialCategories ?? [])
                .Where(static c => Enum.IsDefined(c))
                .Distinct()
                .ToList(),
            RequireWhitelisted = raw.RequireWhitelisted,
            RequireMasterOrExpert = raw.RequireMasterOrExpert,
            VerdictFilter = Enum.IsDefined(raw.VerdictFilter) ? raw.VerdictFilter : OrganizationVerdictFilter.Any,
            MinDifficultyScore = min,
            MaxDifficultyScore = max,
            WhitelistNoteKeyword = noteKw,
        };
    }
}

/// <summary>
/// 按角色匿名标识（CharacterKey）隔离管理的分仓规则存储。
/// 保证同一角色下每名雇员同一时间最多归属 1 条分仓规则，避免归属冲突。
/// </summary>
public sealed class RetainerOrganizationStore
{
    private readonly Dictionary<string, List<RetainerOrganizationRule>> rulesByCharacter = new(StringComparer.Ordinal);

    public RetainerOrganizationStore(Dictionary<string, List<RetainerOrganizationRule>>? initial = null)
    {
        this.LoadFrom(initial);
    }

    public long Revision { get; private set; } = 1;

    public IReadOnlyList<RetainerOrganizationRule> GetRules(string? characterKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey))
        {
            return [];
        }

        return this.rulesByCharacter.TryGetValue(characterKey, out var list) ? list : [];
    }

    public RetainerOrganizationRule AddRule(string characterKey, RetainerOrganizationRule? template = null)
    {
        var list = this.GetOrCreateList(characterKey);
        var rule = template is null ? new RetainerOrganizationRule() : template.Clone();
        if (string.IsNullOrWhiteSpace(rule.RuleId) || list.Any(r => string.Equals(r.RuleId, rule.RuleId, StringComparison.Ordinal)))
        {
            rule.RuleId = RetainerOrganizationRule.NewRuleId();
        }

        // 确保新规则里携带的雇员不与现有规则冲突
        var existingAssigned = list.SelectMany(static r => r.AssignedRetainerKeys).ToHashSet(StringComparer.Ordinal);
        rule.AssignedRetainerKeys = RetainerOrganizationRule.TakeUnassignedKeys(rule.AssignedRetainerKeys, existingAssigned);

        list.Add(rule);
        this.Revision++;
        return rule;
    }

    public bool RemoveRule(string characterKey, string ruleId)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var idx = list.FindIndex(r => string.Equals(r.RuleId, ruleId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        list.RemoveAt(idx);
        this.Revision++;
        return true;
    }

    public bool MoveRule(string characterKey, int fromIndex, int toIndex)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        if (fromIndex < 0 || fromIndex >= list.Count)
        {
            return false;
        }

        var clamped = Math.Clamp(toIndex, 0, list.Count - 1);
        if (clamped == fromIndex)
        {
            return false;
        }

        var rule = list[fromIndex];
        list.RemoveAt(fromIndex);
        list.Insert(clamped, rule);
        this.Revision++;
        return true;
    }

    /// <summary>
    /// 将指定雇员拖入目标规则槽中；若该雇员原先属于其他规则，会自动从原规则移出再放入目标规则。
    /// </summary>
    public bool AssignRetainerToRule(string characterKey, string retainerKey, string targetRuleId, int insertIndex = -1)
    {
        if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var targetRule = list.FirstOrDefault(r => string.Equals(r.RuleId, targetRuleId, StringComparison.Ordinal));
        if (targetRule is null)
        {
            return false;
        }

        var oldRule = list.FirstOrDefault(r => r.AssignedRetainerKeys.Contains(retainerKey, StringComparer.Ordinal));
        if (oldRule is not null && ReferenceEquals(oldRule, targetRule))
        {
            var oldIdx = targetRule.AssignedRetainerKeys.IndexOf(retainerKey);
            var desired = insertIndex < 0 ? targetRule.AssignedRetainerKeys.Count - 1 : Math.Clamp(insertIndex, 0, targetRule.AssignedRetainerKeys.Count - 1);
            if (oldIdx == desired)
            {
                return false;
            }

            targetRule.AssignedRetainerKeys.RemoveAt(oldIdx);
            targetRule.AssignedRetainerKeys.Insert(desired, retainerKey);
            this.Revision++;
            return true;
        }

        if (oldRule is not null)
        {
            oldRule.AssignedRetainerKeys.RemoveAll(k => string.Equals(k, retainerKey, StringComparison.Ordinal));
        }

        if (insertIndex >= 0 && insertIndex <= targetRule.AssignedRetainerKeys.Count)
        {
            targetRule.AssignedRetainerKeys.Insert(insertIndex, retainerKey);
        }
        else
        {
            targetRule.AssignedRetainerKeys.Add(retainerKey);
        }

        this.Revision++;
        return true;
    }

    public bool UnassignRetainer(string characterKey, string retainerKey)
    {
        if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var removed = false;
        foreach (var rule in list)
        {
            if (rule.AssignedRetainerKeys.RemoveAll(k => string.Equals(k, retainerKey, StringComparison.Ordinal)) > 0)
            {
                removed = true;
            }
        }

        if (removed)
        {
            this.Revision++;
        }

        return removed;
    }

    public RetainerOrganizationRule? FindAssignedRule(string characterKey, string retainerKey)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return null;
        }

        return list.FirstOrDefault(r => r.AssignedRetainerKeys.Any(k => string.Equals(k, retainerKey, StringComparison.Ordinal)));
    }

    /// <summary>对换两名雇员的规则归属，保留各自原有的分配位置。</summary>
    public bool SwapRetainerAssignments(string characterKey, string retainerKeyA, string retainerKeyB)
    {
        if (string.IsNullOrWhiteSpace(characterKey)
            || string.IsNullOrWhiteSpace(retainerKeyA)
            || string.IsNullOrWhiteSpace(retainerKeyB)
            || string.Equals(retainerKeyA, retainerKeyB, StringComparison.Ordinal)
            || !this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            return false;
        }

        var replaced = false;
        foreach (var rule in list)
        {
            var keys = rule.AssignedRetainerKeys;
            for (var i = 0; i < keys.Count; i++)
            {
                if (string.Equals(keys[i], retainerKeyA, StringComparison.Ordinal))
                {
                    keys[i] = retainerKeyB;
                    replaced = true;
                }
                else if (string.Equals(keys[i], retainerKeyB, StringComparison.Ordinal))
                {
                    keys[i] = retainerKeyA;
                    replaced = true;
                }
            }
        }

        if (replaced)
        {
            this.Revision++;
        }

        return replaced;
    }

    public void TouchRevision()
    {
        this.Revision++;
    }

    public Dictionary<string, List<RetainerOrganizationRule>> ExportDictionary()
    {
        var result = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal);
        foreach (var (charKey, rules) in this.rulesByCharacter)
        {
            if (rules.Count > 0)
            {
                result[charKey] = rules.Select(static r => r.Clone()).ToList();
            }
        }

        return result;
    }

    public void LoadFrom(Dictionary<string, List<RetainerOrganizationRule>>? source)
    {
        this.rulesByCharacter.Clear();
        foreach (var (charKey, rules) in NormalizeDictionary(source))
        {
            this.rulesByCharacter[charKey] = rules;
        }

        this.Revision++;
    }

    public static Dictionary<string, List<RetainerOrganizationRule>> NormalizeDictionary(
        Dictionary<string, List<RetainerOrganizationRule>>? source)
    {
        var result = new Dictionary<string, List<RetainerOrganizationRule>>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        foreach (var (rawCharKey, rawRules) in source)
        {
            var charKey = (rawCharKey ?? string.Empty).Trim();
            if (charKey.Length == 0 || rawRules is null)
            {
                continue;
            }

            var usedRetainers = new HashSet<string>(StringComparer.Ordinal);
            var usedRuleIds = new HashSet<string>(StringComparer.Ordinal);
            var normalizedList = new List<RetainerOrganizationRule>();

            foreach (var raw in rawRules)
            {
                if (raw is null)
                {
                    continue;
                }

                var norm = RetainerOrganizationRule.Normalize(raw, usedRetainers);
                while (!usedRuleIds.Add(norm.RuleId))
                {
                    norm.RuleId = RetainerOrganizationRule.NewRuleId();
                }

                normalizedList.Add(norm);
            }

            if (normalizedList.Count > 0)
            {
                result[charKey] = normalizedList;
            }
        }

        return result;
    }

    private List<RetainerOrganizationRule> GetOrCreateList(string characterKey)
    {
        if (!this.rulesByCharacter.TryGetValue(characterKey, out var list))
        {
            list = [];
            this.rulesByCharacter[characterKey] = list;
        }

        return list;
    }
}
