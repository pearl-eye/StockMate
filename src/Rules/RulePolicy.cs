using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StockMate.Rules;

/// <summary>
/// 按最低获取难度生成整理建议。
/// </summary>
public sealed class RulePolicy
{
    public const int CurrentVersion = 3;
    public const double DefaultLowDifficultyMaxScore = 2d;
    public const double DefaultPriorityKeepMinScore = 7d;
    public const uint DefaultNpcGilPurchaseMaxUnitPrice = 1000u;
    public const double DefaultExpensiveNpcGilWeight = 8d;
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
    private volatile EvaluationSnapshot snapshot;

    public RulePolicy(
        IEnumerable<SourceRule>? rules = null,
        int savedPolicyVersion = CurrentVersion,
        double lowDifficultyMaxScore = DefaultLowDifficultyMaxScore,
        double priorityKeepMinScore = DefaultPriorityKeepMinScore,
        uint npcGilPurchaseMaxUnitPrice = DefaultNpcGilPurchaseMaxUnitPrice,
        double expensiveNpcGilWeight = DefaultExpensiveNpcGilWeight)
    {
        this.rules = NormalizeRules(rules, savedPolicyVersion);
        this.snapshot = new EvaluationSnapshot(this);
        if (savedPolicyVersion >= CurrentVersion)
        {
            var low = double.IsFinite(lowDifficultyMaxScore) && lowDifficultyMaxScore > 0
                ? lowDifficultyMaxScore : DefaultLowDifficultyMaxScore;
            if (!this.TrySetThresholds(low, priorityKeepMinScore))
            {
                this.TrySetThresholds(low, DefaultPriorityKeepMinScore);
            }

            this.TrySetNpcPurchase(npcGilPurchaseMaxUnitPrice,
                IsValidWeight(expensiveNpcGilWeight) ? expensiveNpcGilWeight : DefaultExpensiveNpcGilWeight);
        }
    }

    public double LowDifficultyMaxScore { get; private set; } = DefaultLowDifficultyMaxScore;
    public double PriorityKeepMinScore { get; private set; } = DefaultPriorityKeepMinScore;
    public uint NpcGilPurchaseMaxUnitPrice { get; private set; } = DefaultNpcGilPurchaseMaxUnitPrice;
    public double ExpensiveNpcGilWeight { get; private set; } = DefaultExpensiveNpcGilWeight;

    public bool TrySetThresholds(double lowDifficultyMaxScore, double priorityKeepMinScore)
    {
        if (!double.IsFinite(lowDifficultyMaxScore) || lowDifficultyMaxScore <= 0
            || !double.IsFinite(priorityKeepMinScore) || priorityKeepMinScore <= lowDifficultyMaxScore)
        {
            return false;
        }

        if (this.LowDifficultyMaxScore != lowDifficultyMaxScore || this.PriorityKeepMinScore != priorityKeepMinScore)
        {
            this.LowDifficultyMaxScore = lowDifficultyMaxScore;
            this.PriorityKeepMinScore = priorityKeepMinScore;
            this.PublishChange();
        }

        return true;
    }

    public bool TrySetNpcPurchase(uint maxUnitPrice, double expensiveWeight)
    {
        if (!IsValidWeight(expensiveWeight))
        {
            return false;
        }

        if (this.NpcGilPurchaseMaxUnitPrice != maxUnitPrice || this.ExpensiveNpcGilWeight != expensiveWeight)
        {
            this.NpcGilPurchaseMaxUnitPrice = maxUnitPrice;
            this.ExpensiveNpcGilWeight = expensiveWeight;
            this.PublishChange();
        }

        return true;
    }

    public static double GetDefaultWeight(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => 0.5,
        AcquisitionSourceType.AnyTimeGathering => 1,
        AcquisitionSourceType.MonsterDrop => 2,
        AcquisitionSourceType.SpecialCurrencyExchange => 3,
        AcquisitionSourceType.TimedGathering => 4,
        AcquisitionSourceType.DesynthOrReduction => 5,
        AcquisitionSourceType.RetainerVenture => 6,
        AcquisitionSourceType.DungeonDrop => 7,
        AcquisitionSourceType.Gardening => 8,
        AcquisitionSourceType.SubmarineAirship => 9,
        _ => DefaultWeight,
    };

    /// <summary>
    /// 每次策略参数变更（调整档位、修改来源难度、修改判定阈值、修改金币购买设置或重置默认）时递增，供知识库递归评估缓存自动失效。
    /// </summary>
    public int Revision { get; private set; } = 1;

    internal EvaluationSnapshot Snapshot => this.snapshot;

    private void PublishChange()
    {
        this.snapshot = new EvaluationSnapshot(this);
        this.Revision++;
    }

    public IReadOnlyList<SourceRule> Rules => this.rules;

    public IReadOnlyList<SourceRule> LowShortcutRules => this.snapshot.Low;

    public IReadOnlyList<SourceRule> HighWeightedRules => this.snapshot.High;

    public IReadOnlyList<SourceRule> UnconfiguredRules => this.snapshot.Unconfigured;

    public static List<SourceRule> CreateDefaultRules() =>
    [
        .. DefaultOrder.Select(static type => new SourceRule
        {
            Type = type,
            Tier = GetDefaultTier(type),
            Weight = GetDefaultWeight(type),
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
        AcquisitionSourceType.NpcGilPurchase => "商店金币购买",
        AcquisitionSourceType.AnyTimeGathering => "随时采集",
        AcquisitionSourceType.TimedGathering => "限时采集",
        AcquisitionSourceType.SpecialCurrencyExchange => "特殊货币兑换",
        AcquisitionSourceType.MonsterDrop => "怪物掉落",
        AcquisitionSourceType.SubmarineAirship => "潜水艇或飞空艇探索",
        AcquisitionSourceType.RetainerVenture => "雇员探索委托",
        AcquisitionSourceType.DungeonDrop => "副本奖励",
        AcquisitionSourceType.DesynthOrReduction => "分解或精选",
        AcquisitionSourceType.Gardening => "园艺栽培或杂交",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "未知的来源类型。"),
    };

    public static string GetShortName(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "金币购买",
        AcquisitionSourceType.AnyTimeGathering => "随时采集",
        AcquisitionSourceType.TimedGathering => "限时采集",
        AcquisitionSourceType.SpecialCurrencyExchange => "特殊货币兑换",
        AcquisitionSourceType.MonsterDrop => "怪物掉落",
        AcquisitionSourceType.SubmarineAirship => "潜水艇或飞空艇探索",
        AcquisitionSourceType.RetainerVenture => "雇员探索",
        AcquisitionSourceType.DungeonDrop => "副本掉落",
        AcquisitionSourceType.DesynthOrReduction => "分解或精选",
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
            var weight = IsValidWeight(rule.Weight) ? rule.Weight : GetDefaultWeight(rule.Type);
            var copy = new SourceRule
            {
                Type = rule.Type,
                Tier = tier,
                Weight = weight,
            };

            rawValid.Add(copy);
            AddToBucket(copy, low, high, unconfigured);
        }

        var preserveCustomOldPolicy = savedPolicyVersion < CurrentVersion && rawValid.Count > 0;
        if (preserveCustomOldPolicy)
        {
            var legacyDefault = (rawValid.Count == DefaultOrder.Length
                    || (rawValid.Count == V1Order.Length && V1Order.All(seen.Contains)))
                && rawValid.All(static r => r.Weight == DefaultWeight && r.Tier == GetDefaultTier(r.Type));
            if (legacyDefault)
            {
                return CreateDefaultRules();
            }

            foreach (var rule in low.Where(static r => r.Weight == DefaultWeight && GetDefaultTier(r.Type) == RuleTier.LowShortcut))
            {
                rule.Weight = GetDefaultWeight(rule.Type);
            }
        }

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
                Weight = GetDefaultWeight(type),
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
        this.LowDifficultyMaxScore = DefaultLowDifficultyMaxScore;
        this.PriorityKeepMinScore = DefaultPriorityKeepMinScore;
        this.NpcGilPurchaseMaxUnitPrice = DefaultNpcGilPurchaseMaxUnitPrice;
        this.ExpensiveNpcGilWeight = DefaultExpensiveNpcGilWeight;
        this.PublishChange();
    }

    /// <summary>
    /// 将待配置来源移入默认档位，保留原有权重。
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
    /// 修改来源权重，待配置来源启用后参与计算。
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
            this.PublishChange();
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
        this.PublishChange();
        return true;
    }

    public RuleVerdict ClassifyScore(double? score) => this.snapshot.ClassifyScore(score);

    public VerdictResult Evaluate(IEnumerable<AcquisitionSourceType>? presentSources) =>
        this.snapshot.Evaluate(presentSources, lowestNpcBuyPrice: null, npcPriceChecked: false);

    public VerdictResult Evaluate(IEnumerable<AcquisitionSourceType>? presentSources, uint? lowestNpcBuyPrice) =>
        this.snapshot.Evaluate(presentSources, lowestNpcBuyPrice, npcPriceChecked: true);

    /// <summary>
    /// 每次递归只读同一份权重和阈值。十类来源的组合有限，商店价格只需区分未计入、平价和高价。
    /// 设置变化时整体替换，旧判定随旧快照一起释放。
    /// </summary>
    internal sealed class EvaluationSnapshot
    {
        private static readonly VerdictResult Pending = new(RuleVerdict.PendingReview, null, [], [], []);
        private readonly (AcquisitionSourceType Type, double Weight)[] enabled;
        private readonly double lowMax;
        private readonly double priorityMin;
        private readonly double expensiveWeight;
        private readonly Dictionary<(uint Sources, bool Expensive), VerdictResult> verdicts = [];

        internal EvaluationSnapshot(RulePolicy policy)
        {
            this.lowMax = policy.LowDifficultyMaxScore;
            this.priorityMin = policy.PriorityKeepMinScore;
            this.NpcGilPurchaseMaxUnitPrice = policy.NpcGilPurchaseMaxUnitPrice;
            this.expensiveWeight = policy.ExpensiveNpcGilWeight;
            this.enabled = policy.rules.Where(static r => r.Tier != RuleTier.Unconfigured)
                .Select(static r => (r.Type, r.Weight)).ToArray();
            this.Low = policy.rules.Where(static r => r.Tier == RuleTier.LowShortcut).ToArray();
            this.High = policy.rules.Where(static r => r.Tier == RuleTier.HighWeighted).ToArray();
            this.Unconfigured = policy.rules.Where(static r => r.Tier == RuleTier.Unconfigured).ToArray();
        }

        internal uint NpcGilPurchaseMaxUnitPrice { get; }
        internal IReadOnlyList<SourceRule> Low { get; }
        internal IReadOnlyList<SourceRule> High { get; }
        internal IReadOnlyList<SourceRule> Unconfigured { get; }

        internal RuleVerdict ClassifyScore(double? score)
        {
            if (score is not double value || !double.IsFinite(value) || value <= 0)
            {
                return RuleVerdict.PendingReview;
            }

            return value <= this.lowMax ? RuleVerdict.LowDifficulty
                : value < this.priorityMin ? RuleVerdict.HighDifficulty : RuleVerdict.PriorityKeep;
        }

        internal VerdictResult Evaluate(IEnumerable<AcquisitionSourceType>? sources, uint? lowestNpcBuyPrice, bool npcPriceChecked)
        {
            uint mask = 0;
            if (sources is IReadOnlyList<AcquisitionSourceType> list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    mask |= SourceBit(list[i]);
                }
            }
            else if (sources is not null)
            {
                foreach (var source in sources)
                {
                    mask |= SourceBit(source);
                }
            }

            var npcBit = SourceBit(AcquisitionSourceType.NpcGilPurchase);
            if (npcPriceChecked && lowestNpcBuyPrice is null or 0)
            {
                mask &= ~npcBit;
            }

            if (mask == 0)
            {
                return Pending;
            }

            var expensive = (mask & npcBit) != 0 && lowestNpcBuyPrice > this.NpcGilPurchaseMaxUnitPrice;
            lock (this.verdicts)
            {
                if (!this.verdicts.TryGetValue((mask, expensive), out var result))
                {
                    result = this.ComputeVerdict(mask, expensive);
                    this.verdicts.Add((mask, expensive), result);
                }

                return result;
            }
        }

        private static uint SourceBit(AcquisitionSourceType type) =>
            (uint)type < DefaultOrder.Length ? 1u << (int)type : 0u;

        private VerdictResult ComputeVerdict(uint mask, bool expensive)
        {
            var low = new List<AcquisitionSourceType>();
            var high = new List<AcquisitionSourceType>();
            var easiest = new List<AcquisitionSourceType>();
            var minimum = double.PositiveInfinity;
            foreach (var (type, weight) in this.enabled)
            {
                if ((mask & SourceBit(type)) == 0)
                {
                    continue;
                }

                var score = type == AcquisitionSourceType.NpcGilPurchase && expensive ? this.expensiveWeight : weight;
                if (!IsValidWeight(score) || score <= 0)
                {
                    continue;
                }

                (score <= this.lowMax ? low : high).Add(type);
                if (score < minimum)
                {
                    minimum = score;
                    easiest.Clear();
                }

                if (score == minimum)
                {
                    easiest.Add(type);
                }
            }

            return easiest.Count == 0 ? Pending : new VerdictResult(
                this.ClassifyScore(minimum), minimum, low.AsReadOnly(), high.AsReadOnly(), easiest.AsReadOnly(),
                expensive && easiest.Contains(AcquisitionSourceType.NpcGilPurchase));
        }
    }

    public string Describe()
    {
        var sources = this.rules.Select(static rule => GetDisplayName(rule.Type) + " " +
            (rule.Tier == RuleTier.Unconfigured ? "待设置" : rule.Weight == 0 ? "停用"
                : rule.Weight.ToString("G", CultureInfo.InvariantCulture)));
        return $"可精简上限 {this.LowDifficultyMaxScore}，优先保留下限 {this.PriorityKeepMinScore}，"
            + $"平价上限 {this.NpcGilPurchaseMaxUnitPrice} 金币，高价购买难度 {this.ExpensiveNpcGilWeight}。"
            + string.Join("、", sources);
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

    private SourceRule? FindRule(AcquisitionSourceType type) =>
        this.rules.FirstOrDefault(rule => rule.Type == type);
}
