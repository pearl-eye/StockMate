using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StockMate.Rules;

/// <summary>
/// 用户可配置的来源档位与高难度权重策略。
/// </summary>
public sealed class RulePolicy
{
    public const int CurrentVersion = 2;
    public const double DefaultWeight = 1d;
    public const double DisabledWeight = 0d;

    private static readonly AcquisitionSourceType[] V1Order =
    [
        AcquisitionSourceType.NpcGilPurchase,
        AcquisitionSourceType.AnyTimeGathering,
        AcquisitionSourceType.TimedGathering,
        AcquisitionSourceType.SpecialCurrencyExchange,
        AcquisitionSourceType.MonsterDrop,
    ];

    private static readonly AcquisitionSourceType[] DefaultOrder =
    [
        AcquisitionSourceType.NpcGilPurchase,
        AcquisitionSourceType.AnyTimeGathering,
        AcquisitionSourceType.TimedGathering,
        AcquisitionSourceType.SpecialCurrencyExchange,
        AcquisitionSourceType.MonsterDrop,
        AcquisitionSourceType.SubmarineAirship,
        AcquisitionSourceType.RetainerVenture,
        AcquisitionSourceType.DungeonDrop,
        AcquisitionSourceType.DesynthOrReduction,
        AcquisitionSourceType.Gardening,
    ];

    private readonly List<SourceRule> rules;

    public RulePolicy(IEnumerable<SourceRule>? rules = null, int savedPolicyVersion = CurrentVersion)
    {
        this.rules = NormalizeRules(rules, savedPolicyVersion);
    }

    /// <summary>
    /// 每次策略被修改（换档、改权重、重置默认）时递增，供知识库递归评估缓存自动失效。
    /// </summary>
    public int Revision { get; private set; } = 1;

    public IReadOnlyList<SourceRule> Rules => this.rules;

    public IReadOnlyList<SourceRule> LowShortcutRules =>
        this.rules.Where(static rule => rule.Tier == RuleTier.LowShortcut).ToArray();

    public IReadOnlyList<SourceRule> HighWeightedRules =>
        this.rules.Where(static rule => rule.Tier == RuleTier.HighWeighted).ToArray();

    public IReadOnlyList<SourceRule> UnconfiguredRules =>
        this.rules.Where(static rule => rule.Tier == RuleTier.Unconfigured).ToArray();

    public static List<SourceRule> CreateDefaultRules() =>
    [
        .. DefaultOrder.Select(static type => new SourceRule
        {
            Type = type,
            Tier = GetDefaultTier(type),
            Weight = DefaultWeight,
        }),
    ];

    public static RuleTier GetDefaultTier(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase or AcquisitionSourceType.AnyTimeGathering => RuleTier.LowShortcut,
        AcquisitionSourceType.TimedGathering
            or AcquisitionSourceType.SpecialCurrencyExchange
            or AcquisitionSourceType.MonsterDrop
            or AcquisitionSourceType.SubmarineAirship
            or AcquisitionSourceType.RetainerVenture
            or AcquisitionSourceType.DungeonDrop
            or AcquisitionSourceType.DesynthOrReduction
            or AcquisitionSourceType.Gardening => RuleTier.HighWeighted,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "未知的来源类型。"),
    };

    public static string GetDisplayName(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "金币 NPC 直购",
        AcquisitionSourceType.AnyTimeGathering => "随时采集",
        AcquisitionSourceType.TimedGathering => "限时采集",
        AcquisitionSourceType.SpecialCurrencyExchange => "特殊货币兑换",
        AcquisitionSourceType.MonsterDrop => "怪物掉落",
        AcquisitionSourceType.SubmarineAirship => "潜水艇 / 飞空艇探索",
        AcquisitionSourceType.RetainerVenture => "雇员探索委托",
        AcquisitionSourceType.DungeonDrop => "副本掉落 / 宝箱",
        AcquisitionSourceType.DesynthOrReduction => "分解 / 精选",
        AcquisitionSourceType.Gardening => "园艺栽培 / 杂交",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "未知的来源类型。"),
    };

    public static string GetShortName(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "金币直购",
        AcquisitionSourceType.AnyTimeGathering => "随时采集",
        AcquisitionSourceType.TimedGathering => "限时采集",
        AcquisitionSourceType.SpecialCurrencyExchange => "特殊货币",
        AcquisitionSourceType.MonsterDrop => "怪物掉落",
        AcquisitionSourceType.SubmarineAirship => "潜水艇/飞空艇",
        AcquisitionSourceType.RetainerVenture => "雇员探索",
        AcquisitionSourceType.DungeonDrop => "副本掉落",
        AcquisitionSourceType.DesynthOrReduction => "分解/精选",
        AcquisitionSourceType.Gardening => "园艺栽培",
        _ => string.Empty,
    };

    public static bool IsValidWeight(double weight) => double.IsFinite(weight) && weight >= 0d;

    /// <summary>
    /// 去重、补全缺失类型、修正非法数值，并规范为“低难度档 → 高难度档 → 待配置档”的顺序。
    /// 若老用户从旧策略版本升级且曾自定义过旧策略，新增来源进入 Unconfigured 档，不静默修改其原策略；
    /// 若旧配置仍与旧默认完全一致（或全新安装），则直接按新默认档位就位。
    /// </summary>
    public static List<SourceRule> NormalizeRules(
        IEnumerable<SourceRule>? source,
        int savedPolicyVersion = CurrentVersion)
    {
        var low = new List<SourceRule>();
        var high = new List<SourceRule>();
        var unconfigured = new List<SourceRule>();
        var seen = new HashSet<AcquisitionSourceType>();
        var rawValid = new List<SourceRule>();

        foreach (var rule in source ?? [])
        {
            if (rule is null || !Enum.IsDefined(rule.Type) || !seen.Add(rule.Type))
            {
                continue;
            }

            var tier = Enum.IsDefined(rule.Tier) ? rule.Tier : GetDefaultTier(rule.Type);
            var weight = IsValidWeight(rule.Weight) ? rule.Weight : DefaultWeight;
            var copy = new SourceRule
            {
                Type = rule.Type,
                Tier = tier,
                Weight = weight,
            };

            rawValid.Add(copy);
            AddToBucket(copy, low, high, unconfigured);
        }

        var preserveCustomOldPolicy = savedPolicyVersion < CurrentVersion
            && rawValid.Count > 0
            && !IsExactV1DefaultPolicy(rawValid);

        foreach (var type in DefaultOrder)
        {
            if (!seen.Add(type))
            {
                continue;
            }

            var tier = preserveCustomOldPolicy ? RuleTier.Unconfigured : GetDefaultTier(type);
            var added = new SourceRule
            {
                Type = type,
                Tier = tier,
                Weight = DefaultWeight,
            };
            AddToBucket(added, low, high, unconfigured);
        }

        low.AddRange(high);
        low.AddRange(unconfigured);
        return low;
    }

    public void ResetToDefaults()
    {
        this.rules.Clear();
        this.rules.AddRange(CreateDefaultRules());
        this.Revision++;
    }

    /// <summary>
    /// 将所有处于“待配置”状态的新来源按默认档位（权重 1）加入生效列表。
    /// </summary>
    public bool AssignAllUnconfiguredToDefaults()
    {
        var pending = this.UnconfiguredRules;
        if (pending.Count == 0)
        {
            return false;
        }

        foreach (var rule in pending)
        {
            this.MoveToTier(rule.Type, GetDefaultTier(rule.Type), -1);
        }

        return true;
    }

    /// <summary>
    /// 修改某个来源类型的权重。低难度/待配置档位下保存该值但不参与判定，便于拖回高难度档时恢复。
    /// </summary>
    public bool TrySetWeight(AcquisitionSourceType type, double weight)
    {
        if (!IsValidWeight(weight))
        {
            return false;
        }

        var rule = this.FindRule(type);
        if (rule is null)
        {
            return false;
        }

        if (rule.Weight != weight)
        {
            rule.Weight = weight;
            this.Revision++;
        }

        return true;
    }

    /// <summary>
    /// 将来源移动到指定档位。targetIndex 为移动完成后在该档位内的位置；小于 0 表示放到末尾。
    /// 跨档移动时保留原权重。
    /// </summary>
    public bool MoveToTier(AcquisitionSourceType type, RuleTier tier, int targetIndex = -1)
    {
        if (!Enum.IsDefined(tier))
        {
            throw new ArgumentOutOfRangeException(nameof(tier), tier, "未知的规则档位。");
        }

        var rule = this.FindRule(type);
        if (rule is null)
        {
            return false;
        }

        var low = this.rules.Where(static item => item.Tier == RuleTier.LowShortcut).ToList();
        var high = this.rules.Where(static item => item.Tier == RuleTier.HighWeighted).ToList();
        var unconfigured = this.rules.Where(static item => item.Tier == RuleTier.Unconfigured).ToList();

        GetBucket(rule.Tier, low, high, unconfigured).Remove(rule);

        rule.Tier = tier;
        var target = GetBucket(tier, low, high, unconfigured);
        var index = targetIndex < 0 ? target.Count : Math.Clamp(targetIndex, 0, target.Count);
        target.Insert(index, rule);

        this.rules.Clear();
        this.rules.AddRange(low);
        this.rules.AddRange(high);
        this.rules.AddRange(unconfigured);
        this.Revision++;
        return true;
    }

    /// <summary>
    /// 按当前策略判定物品。
    /// 低难度捷径命中即判低；否则已启用（权重 &gt; 0）的高难度来源命中即判高，
    /// 难度分取命中高难度来源的最小权重；待配置来源不参与判定；都没有则待判定。
    /// </summary>
    public VerdictResult Evaluate(IEnumerable<AcquisitionSourceType>? presentSources)
    {
        var present = new HashSet<AcquisitionSourceType>();
        if (presentSources is not null)
        {
            foreach (var type in presentSources)
            {
                if (Enum.IsDefined(type))
                {
                    present.Add(type);
                }
            }
        }

        if (present.Count == 0)
        {
            return Pending();
        }

        var lowHits = this.LowShortcutRules
            .Where(rule => present.Contains(rule.Type))
            .Select(static rule => rule.Type)
            .ToArray();
        if (lowHits.Length > 0)
        {
            return new VerdictResult(RuleVerdict.LowDifficulty, null, lowHits, [], []);
        }

        var highHits = this.HighWeightedRules
            .Where(rule => present.Contains(rule.Type) && rule.Weight > DisabledWeight)
            .ToArray();
        if (highHits.Length == 0)
        {
            return Pending();
        }

        var score = highHits.Min(static rule => rule.Weight);
        return new VerdictResult(
            RuleVerdict.HighDifficulty,
            score,
            [],
            highHits.Select(static rule => rule.Type).ToArray(),
            highHits.Where(rule => rule.Weight == score).Select(static rule => rule.Type).ToArray());
    }

    public string Describe()
    {
        var low = this.LowShortcutRules.Count == 0
            ? "（无）"
            : string.Join("、", this.LowShortcutRules.Select(static rule => GetDisplayName(rule.Type)));

        var high = this.HighWeightedRules.Count == 0
            ? "（无）"
            : string.Join(
                "、",
                this.HighWeightedRules.Select(static rule => rule.Weight > DisabledWeight
                    ? $"{GetDisplayName(rule.Type)}（权重 {rule.Weight.ToString("0.##", CultureInfo.InvariantCulture)}）"
                    : $"{GetDisplayName(rule.Type)}（不参与）"));

        var unconfigured = this.UnconfiguredRules;
        var extra = unconfigured.Count > 0
            ? $"；待配置：{string.Join("、", unconfigured.Select(static rule => GetDisplayName(rule.Type)))}"
            : string.Empty;

        return $"低难度捷径：{low}；高难度加权：{high}{extra}";
    }

    private static bool IsExactV1DefaultPolicy(IReadOnlyList<SourceRule> rawValid)
    {
        if (rawValid.Count != V1Order.Length)
        {
            return false;
        }

        for (var i = 0; i < V1Order.Length; i++)
        {
            var expectedType = V1Order[i];
            var actual = rawValid[i];
            if (actual.Type != expectedType
                || actual.Tier != GetDefaultTier(expectedType)
                || actual.Weight != DefaultWeight)
            {
                return false;
            }
        }

        return true;
    }

    private static void AddToBucket(
        SourceRule rule,
        List<SourceRule> low,
        List<SourceRule> high,
        List<SourceRule> unconfigured)
    {
        GetBucket(rule.Tier, low, high, unconfigured).Add(rule);
    }

    private static List<SourceRule> GetBucket(
        RuleTier tier,
        List<SourceRule> low,
        List<SourceRule> high,
        List<SourceRule> unconfigured) => tier switch
    {
        RuleTier.LowShortcut => low,
        RuleTier.HighWeighted => high,
        RuleTier.Unconfigured => unconfigured,
        _ => high,
    };

    private static VerdictResult Pending() => new(RuleVerdict.PendingReview, null, [], [], []);

    private SourceRule? FindRule(AcquisitionSourceType type) =>
        this.rules.FirstOrDefault(rule => rule.Type == type);
}
