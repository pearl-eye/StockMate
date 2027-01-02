using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;
using Newtonsoft.Json;
using StockMate.Automation;
using StockMate.Market;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.SpecialWeapons;

namespace StockMate;

public enum UiThemeMode
{
    AutoGameTheme = 0,
    DarkClassic = 1,
    LightParchment = 2,
    ClassicBlue = 3,
    ClearBlue = 4,
}

public enum UiRenderEngine
{
    ImGui = 0,
    NativeAddonToolkit = 1,
}

public enum NativeWindowStylePreset
{
    Standard = 0,
    Island = 1,
    OccultCrescent = 2,
    BlueMage = 3,
    CosmicExploration = 4,
    Lobby = 5,
}

/// <summary>
/// StockMate 的持久化配置模型（界面设置、功能开关、特殊武器、市价、规则策略、白名单覆盖与分仓规则）。
/// </summary>
public sealed class Configuration : IPluginConfiguration
{
    public UiThemeMode ThemeMode { get; set; } = UiThemeMode.AutoGameTheme;

    public UiFontSettings UiFont { get; set; } = new();

    public UiRenderEngine UiEngine { get; set; } = UiRenderEngine.NativeAddonToolkit;

    public NativeWindowStylePreset NativeWindowStyle { get; set; } = NativeWindowStylePreset.Standard;

    public bool EnableBagContextMenu { get; set; } = true;

    public bool EnableRetainerListQuickBar { get; set; } = true;

    public BellQuickBarSettings BellQuickBar { get; set; } = new();

    public bool EnableAutoBellInteract { get; set; } = true;

    public bool MergeIncludePlayerBagPartials { get; set; } = true;

    public bool MergeOpenTargetAfterRetrieve { get; set; } = true;

    public bool EnableRecipeNotePanel { get; set; } = true;

    public RecipeNoteDockMode RecipeNoteDockMode { get; set; } = RecipeNoteDockMode.Auto;

    public float RecipeNoteX { get; set; } = -1f;

    public float RecipeNoteY { get; set; } = -1f;

    public bool AutoSwitchSaddleBagWindow { get; set; } = true;

    internal event Action? AutoProtectionChanged;

    public bool AutoProtectSpecialWeapons
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            this.AutoProtectionChanged?.Invoke();
        }
    } = true;

    public bool SpecialWeaponLinearProgress { get; set; } = true;

    public SpecialWeaponSeriesGroup SpecialWeaponActiveGroup { get; set; } = SpecialWeaponSeriesGroup.Ultimate;

    public string SpecialWeaponSelectedSeriesCode { get; set; } = "Ultimate";

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public MarketConfiguration Market { get; set; } = new();

    public int Version { get; set; } = RulePolicy.CurrentVersion;

    public int RulePolicyVersion { get; set; } = RulePolicy.CurrentVersion;

    /// <summary>单调递增的保存序号，用于在主文件异常时准确识别最新备份。</summary>
    public long SaveSequence { get; set; }

    /// <summary>最近一次实际落盘的 UTC 时间戳。</summary>
    public DateTime SavedAtUtc { get; set; }

    public double LowDifficultyMaxScore { get; set; } = RulePolicy.DefaultLowDifficultyMaxScore;
    public double PriorityKeepMinScore { get; set; } = RulePolicy.DefaultPriorityKeepMinScore;
    public uint NpcGilPurchaseMaxUnitPrice { get; set; } = RulePolicy.DefaultNpcGilPurchaseMaxUnitPrice;
    public double ExpensiveNpcGilWeight { get; set; } = RulePolicy.DefaultExpensiveNpcGilWeight;

    /// <summary>
    /// 初始保持空列表并要求反序列化替换整个列表，避免默认规则与反序列化结果拼接导致用户权重被覆盖。
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<SourceRule> Rules { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<WhitelistGroupDefinition> WhitelistGroups { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<ManualItemOverrideEntry> ManualOverrides { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, List<RetainerOrganizationRule>> OrganizationRulesByCharacter { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 修正手工修改或旧版本配置造成的缺失、重复与非法数值。
    /// 若老用户自定义过旧版本策略，新增来源进入待配置状态，不静默修改其已有规则。
    /// </summary>
    public void Normalize()
    {
        this.Market ??= new();
        this.Market.Normalize();
        this.BellQuickBar = (this.BellQuickBar ?? new BellQuickBarSettings()).Normalize();
        this.UiFont = (this.UiFont ?? new UiFontSettings()).Normalize();
        if (!Enum.IsDefined(this.ThemeMode))
        {
            this.ThemeMode = UiThemeMode.AutoGameTheme;
        }

        if (!Enum.IsDefined(this.UiEngine))
        {
            this.UiEngine = UiRenderEngine.NativeAddonToolkit;
        }

        if (!Enum.IsDefined(this.NativeWindowStyle))
        {
            this.NativeWindowStyle = NativeWindowStylePreset.Standard;
        }

        if (!Enum.IsDefined(this.RecipeNoteDockMode))
        {
            this.RecipeNoteDockMode = RecipeNoteDockMode.Auto;
        }

        if (!Enum.IsDefined(this.SpecialWeaponActiveGroup))
        {
            this.SpecialWeaponActiveGroup = SpecialWeaponSeriesGroup.Ultimate;
        }

        if (string.IsNullOrWhiteSpace(this.SpecialWeaponSelectedSeriesCode))
        {
            this.SpecialWeaponSelectedSeriesCode = "Ultimate";
        }

        if (!float.IsFinite(this.RecipeNoteX))
        {
            this.RecipeNoteX = -1f;
        }

        if (!float.IsFinite(this.RecipeNoteY))
        {
            this.RecipeNoteY = -1f;
        }

        if (this.SaveSequence < 0)
        {
            this.SaveSequence = 0;
        }

        this.ApplyPolicy(this.CreatePolicy());
        this.Version = RulePolicy.CurrentVersion;
        var (normOverrides, normGroups) = ManualOverrideStore.NormalizeAll(this.ManualOverrides, this.WhitelistGroups);
        this.ManualOverrides = normOverrides;
        this.WhitelistGroups = normGroups;
        this.OrganizationRulesByCharacter = RetainerOrganizationStore.NormalizeDictionary(this.OrganizationRulesByCharacter, normGroups);
    }

    public int GetEffectivePolicyVersion() => Math.Max(0, Math.Min(this.Version, this.RulePolicyVersion));

    public RulePolicy CreatePolicy() => new(this.Rules, this.GetEffectivePolicyVersion(),
        this.LowDifficultyMaxScore, this.PriorityKeepMinScore, this.NpcGilPurchaseMaxUnitPrice, this.ExpensiveNpcGilWeight);

    public ManualOverrideStore CreateManualOverrides(RetainerOrganizationStore? organizationRules = null) =>
        new(this.ManualOverrides, this.WhitelistGroups, organizationRules);

    public RetainerOrganizationStore CreateOrganizationStore() => new(this.OrganizationRulesByCharacter, this.WhitelistGroups);

    public void ApplyPolicy(RulePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        this.Rules = policy.Rules.Select(static rule => rule.Clone()).ToList();
        this.LowDifficultyMaxScore = policy.LowDifficultyMaxScore;
        this.PriorityKeepMinScore = policy.PriorityKeepMinScore;
        this.NpcGilPurchaseMaxUnitPrice = policy.NpcGilPurchaseMaxUnitPrice;
        this.ExpensiveNpcGilWeight = policy.ExpensiveNpcGilWeight;
        this.RulePolicyVersion = RulePolicy.CurrentVersion;
        this.Version = RulePolicy.CurrentVersion;
    }

    public void ApplyManualOverrides(ManualOverrideStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.ManualOverrides = store.ExportList();
        this.WhitelistGroups = store.ExportGroups();
    }

    public void ApplyOrganizationRules(RetainerOrganizationStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.OrganizationRulesByCharacter = store.ExportDictionary();
    }

    public void ResetRulePolicyToDefaults()
    {
        this.ApplyPolicy(new RulePolicy());
    }
}
