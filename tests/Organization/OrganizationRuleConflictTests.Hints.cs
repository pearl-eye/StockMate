using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Rules;
using Xunit;
using static StockMate.Inventory.OrganizationStorageKeys;

namespace StockMate.OrganizationTests;

public sealed partial class OrganizationRuleConflictTests
{
    [Theory]
    [InlineData(false, "等待物品信息", "生效中")]
    [InlineData(true, "等待物品信息，1/2 个仓库可用", "生效中，1/2 个仓库可用")]
    public void HintsFollowPreviewReadinessWithoutEditingTheRule(bool partial, string waiting, string active)
    {
        var store = new ManualOverrideStore();
        var analysis = new OrganizationRuleAnalysis(store, id => Fact(id));
        var first = Pinned("first", A, Bait);
        if (partial)
        {
            first.AssignedRetainerKeys.Add(PremiumSaddleBagKey);
        }

        RetainerOrganizationRule[] rules = [first, Pinned("second", B, Bait)];
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(PremiumSaddleBagKey, available: false)];
        var byKey = targets.ToDictionary(t => t.StorageKey);
        var inputs = Inputs();
        foreach (var ready in new[] { false, true, false, true })
        {
            Assert.True(analysis.Update(inputs with { Ready = ready }, 1, rules, targets));
            var state = analysis.RuleSet.States[0];
            Assert.True(state.Active);
            var (text, tone) = OrganizationRuleHints.Status(state, analysis.KnowledgeReady, "万能拟饵");
            Assert.Equal($"{(ready ? active : waiting)}  ·  万能拟饵", text);
            Assert.Equal(ready ? OrganizationRuleTone.Active : OrganizationRuleTone.Muted, tone);
            var tooltip = OrganizationRuleHints.StatusTooltip(state, analysis.KnowledgeReady, byKey);
            Assert.Equal(!ready, tooltip.Contains("预览会自动更新"));
            Assert.Equal(partial, tooltip.Contains("未开通高级陆行鸟鞍囊"));
            if (!ready)
            {
                Assert.Empty(analysis.Configured);
                Assert.Empty(analysis.Dashboard(OrganizationPlanResult.Empty).ByLowerRule);
                Assert.Equal(0, analysis.RuleSet.ResolvedCount);
                continue;
            }

            var plan = Plan(analysis.RuleSet, targets, analysis.ResolveFact(Bait));
            Assert.Equal(first.RuleId, Assert.Single(plan.Moves).MatchedRuleId);
            Assert.Equal(1, analysis.Dashboard(plan).InventoryKinds);
        }
    }

    [Theory]
    [InlineData("disabled", "已停用", "")]
    [InlineData("empty", "请选择物品类型", "")]
    [InlineData("unassigned", "尚未分配仓库", "添加仓库")]
    [InlineData("missing", "找不到已分配的仓库", "重新分配")]
    [InlineData("unavailable", "已分配的仓库当前均不可用", "雇员当前不可用")]
    [InlineData("scan", "本次登录尚未完成库存扫描", "一键扫描全部雇员")]
    [InlineData("mixed", "本次登录尚未完成库存扫描，部分仓库未找到", "重新分配")]
    public void HintsKeepConfigurationAndScanProblemsVisibleWhileLoading(string scenario, string label, string action)
    {
        var rule = Rule("rule", A);
        var targets = new[] { Target(A, available: scenario != "unavailable", scanned: scenario is not ("scan" or "mixed")) };
        switch (scenario)
        {
            case "disabled":
                rule.Enabled = false;
                rule.MaterialCategories.Clear();
                rule.AssignedRetainerKeys.Clear();
                break;
            case "empty":
                rule.MaterialCategories.Clear();
                rule.AssignedRetainerKeys.Clear();
                break;
            case "unassigned": rule.AssignedRetainerKeys.Clear(); break;
            case "missing": rule.AssignedRetainerKeys = [C]; break;
            case "mixed": rule.AssignedRetainerKeys.Add(C); break;
        }

        var state = new OrganizationRuleSet([rule], targets).States[0];
        var summary = rule.FormatConditionSummary();
        var (text, tone) = OrganizationRuleHints.Status(state, false, summary);
        Assert.StartsWith(label, text);
        Assert.Equal(scenario == "disabled" ? OrganizationRuleTone.Muted : OrganizationRuleTone.Warning, tone);
        Assert.Equal((text, tone), OrganizationRuleHints.Status(state, true, summary));
        var tooltip = OrganizationRuleHints.StatusTooltip(state, false, targets.ToDictionary(t => t.StorageKey));
        Assert.DoesNotContain("等待物品信息", text);
        Assert.DoesNotContain("预览会自动更新", tooltip);
        Assert.DoesNotContain(C, tooltip);
        if (action.Length > 0)
        {
            Assert.Contains(action, tooltip);
        }
    }

    [Theory]
    [InlineData(SaddleBagKey, false, true, "不可用", "尚未解锁陆行鸟鞍囊")]
    [InlineData(PremiumSaddleBagKey, false, true, "不可用", "未开通高级陆行鸟鞍囊")]
    [InlineData(SaddleBagKey, true, false, "待刷新", "刷新背包鸟包库存")]
    [InlineData(PremiumSaddleBagKey, true, false, "待刷新", "刷新背包鸟包库存")]
    [InlineData(A, true, false, "待扫描", "一键扫描全部雇员")]
    public void HintsDistinguishUnavailableAndUnscannedStorage(
        string key, bool available, bool scanned, string label, string reason)
    {
        var target = Target(key, available, scanned);
        var state = new OrganizationRuleSet([Rule("rule", key)], [target]).States[0];
        Assert.Equal(label, OrganizationRuleHints.StorageLabel(target));
        var issue = OrganizationRuleHints.StorageIssue(target);
        Assert.Contains(target.Name, issue);
        Assert.Contains(reason, issue);
        Assert.Equal(issue, OrganizationRuleHints.StatusTooltip(state, false,
            new Dictionary<string, OrganizationStorageTarget> { [key] = target }));
        Assert.Equal(available ? OrganizationRuleStatus.AwaitingScan : OrganizationRuleStatus.Unavailable, state.Status);
    }

    [Fact]
    public void HintsDoNotDescribeUnknownAccessAsAnExpiredSubscription()
    {
        var pages = InventoryValidityEvaluator.EvaluateLogicalContainerPages(
            InventoryScope.PremiumSaddleBag, null, [], new InventoryLiveContext { SessionStartedAtUtc = DateTime.UnixEpoch });
        var unknown = OrganizationStorageTarget.FromSaddleBag(pages, true, null, false);
        var locked = OrganizationStorageTarget.FromSaddleBag(pages, false, false, false);
        Assert.Contains("开通状态尚未确认", OrganizationRuleHints.StorageIssue(unknown));
        Assert.DoesNotContain("未开通", OrganizationRuleHints.StorageIssue(unknown));
        Assert.Contains("高级陆行鸟鞍囊", OrganizationRuleHints.StorageIssue(locked));
        Assert.Contains("尚未解锁陆行鸟鞍囊", OrganizationRuleHints.StorageIssue(locked));
        Assert.Equal("未找到", OrganizationRuleHints.StorageLabel(null));
    }

    [Fact]
    public void HintsOnlyPauseTheRemovedSelection()
    {
        var rules = new RetainerOrganizationStore();
        var store = new ManualOverrideStore(organizationRules: rules);
        var group = store.CreateGroup("鱼饵").GroupId;
        var rule = rules.AddRule("player", Whitelist("list", A, group));
        var targets = new[] { Target(A) };
        var byKey = targets.ToDictionary(t => t.StorageKey);
        OrganizationRuleState State() => new OrganizationRuleSet([rule], targets, store).States[0];

        Assert.True(store.DeleteGroup(group));
        var paused = State();
        Assert.True(paused.PausedGroup);
        var summary = rule.FormatConditionSummary(resolveWhitelistGroupName: store.GetGroupName);
        Assert.Contains("尚未选择有效物品条件", OrganizationRuleHints.Status(paused, false, summary).Text);
        Assert.Contains("选择分组或特殊武器", OrganizationRuleHints.StatusTooltip(paused, false, byKey));
        Assert.DoesNotContain("清空", OrganizationRuleHints.StatusTooltip(paused, false, byKey));
        rule.TargetItemIds.Add(Bait);
        var other = State();
        Assert.Contains("指定物品不受影响", OrganizationRuleHints.StatusTooltip(other, true, byKey));
        Assert.Equal(OrganizationRuleTone.Active, OrganizationRuleHints.Status(other, true, summary).Tone);
    }

    [Fact]
    public void HintsExplainHowToRemoveAnInvalidGroupWhenAnotherGroupIsSelected()
    {
        var store = new ManualOverrideStore();
        var group = store.CreateGroup("鱼饵").GroupId;
        var rule = Whitelist("list", A, "missing-id");
        var targets = new[] { Target(A) };
        var byKey = targets.ToDictionary(t => t.StorageKey);
        OrganizationRuleState State() => new OrganizationRuleSet([rule], targets, store).States[0];
        string Summary() => rule.FormatConditionSummary(resolveWhitelistGroupName: store.GetGroupName);

        Assert.Contains("尚未选择有效物品条件", OrganizationRuleHints.Status(State(), false, Summary()).Text);
        rule.WhitelistGroupIds.Add(group);
        var missing = State();
        var hint = OrganizationRuleHints.StatusTooltip(missing, false, byKey);
        Assert.Contains("白名单分组已失效", hint);
        Assert.Contains("「白名单分组」", hint);
        Assert.Contains("「清空」", hint);
        Assert.DoesNotContain("missing-id", hint);
        Assert.Equal(OrganizationRuleTone.Muted, OrganizationRuleHints.Status(missing, false, Summary()).Tone);

        rule.RemoveWhitelistGroups();
        rule.WhitelistGroupIds.Add(group);
        var restored = State();
        Assert.Empty(OrganizationRuleHints.StatusTooltip(restored, true, byKey));
        Assert.Equal(OrganizationRuleTone.Active, OrganizationRuleHints.Status(restored, true, Summary()).Tone);
    }

    [Fact]
    public void HintsExplainTwoLegacyNoteRulesWithoutStockOrProtection()
    {
        var store = new ManualOverrideStore();
        store.SetNote(Bait, "捕鱼自用");
        Assert.False(store.IsProtected(Bait));
        var used = new HashSet<string>();
        RetainerOrganizationRule NoteRule(string key, string keyword) => RetainerOrganizationRule.Normalize(
            new() { ItemScope = RuleItemScope.AllItems, AssignedRetainerKeys = [key], WhitelistNoteKeyword = keyword }, used);
        var first = NoteRule(A, "捕鱼");
        var second = NoteRule(B, "自用");
        var analysis = new OrganizationRuleAnalysis(store, id => Fact(id, store));
        analysis.Update(Inputs(), 1, [first, second], [Target(A), Target(B)]);
        var report = analysis.Dashboard(OrganizationPlanResult.Empty);
        var summary = OrganizationRuleHints.ConflictSummary(report, "玩家背包");
        Assert.Equal(1, report.ConfiguredOnlyKinds);
        Assert.Equal(0, report.Quantity);
        Assert.Contains("1 种物品仅在配置中重复", summary);
        Assert.Contains("共涉及 2 条规则", summary);
        Assert.DoesNotContain("件", summary);
        var pair = Assert.Single(report.ByLowerRule[second.RuleId]);
        Assert.Equal([Bait], pair.OverlappingItemIds);
        Assert.Same(first, pair.Higher.Rule);
        var hint = OrganizationRuleHints.RuleConflict(pair, "捕鱼");
        Assert.Contains("仅在配置中重复", hint);
        Assert.Contains("优先匹配规则 1「捕鱼」", hint);
        Assert.Contains("旧版备注条件", OrganizationRuleHints.RuleSummaryHelp);
        Assert.Contains("没有库存", OrganizationRuleHints.RuleSummaryHelp);
    }

    [Fact]
    public void HintsSeparateInventoryAndConfiguredKindsAndKeepTheFirstEffectiveRuleNumber()
    {
        var disabled = Rule("paused", SaddleBagKey);
        disabled.Enabled = false;
        var category = Rule("鱼饵", A);
        var second = Pinned("指定", B, Bait, Bait + 1);
        var third = Pinned("备用", C, Bait, Bait + 1);
        OrganizationStorageTarget[] targets = [Target(A), Target(B), Target(C), Target(SaddleBagKey)];
        var analysis = new OrganizationRuleAnalysis(new(), id => Fact(id));
        analysis.Update(Inputs(), 1, [disabled, category, second, third], targets);
        var bag = Page(InventoryScope.PlayerBag, 7);
        bag.Items.Add(new() { ItemId = Bait, Quantity = 2, IsHq = true, Slot = 1 });
        var plan = Plan(analysis.RuleSet, targets, Fact(), OrganizationSourceScopes.All, bag, Page(InventoryScope.SaddleBag, 4));
        var report = analysis.Dashboard(plan);
        var summary = OrganizationRuleHints.ConflictSummary(report, "全部可用来源");
        Assert.Contains("1 种物品（13 件）", summary);
        Assert.Contains("另有 1 种仅在配置中重复", summary);
        Assert.Contains("共涉及 3 条规则", summary);
        Assert.Equal(2, report.ByLowerRule.Count);
        foreach (var rule in new[] { second, third })
        {
            var pair = Assert.Single(report.ByLowerRule[rule.RuleId]);
            Assert.Same(category, pair.Higher.Rule);
            var hint = OrganizationRuleHints.RuleConflict(pair, pair.Higher.Rule.Name);
            Assert.Contains("均优先匹配规则 2「鱼饵」", hint);
            Assert.Contains("另有 1 种仅在配置中重复", hint);
        }

        var preview = OrganizationConflictReport.ForPlan(analysis.RuleSet, plan);
        var previewText = OrganizationRuleHints.ConflictSummary(preview, "所选来源");
        Assert.Contains("所选来源中有 1 种物品（13 件）", previewText);
        Assert.DoesNotContain("配置", previewText);
        Assert.Contains("第一条匹配的有效规则", OrganizationRuleHints.PreviewSummaryHelp);
        Assert.Contains("同一规则中的其他仓库", OrganizationRuleHints.PreviewSummaryHelp);
    }

    [Fact]
    public void HintsOnlyReportRangeOverlapForItemsInThePreview()
    {
        var first = Rule("分类", A);
        var second = Pinned("指定", B, Bait);
        OrganizationStorageTarget[] targets = [Target(A), Target(B)];
        var analysis = new OrganizationRuleAnalysis(new(), id => Fact(id));
        analysis.Update(Inputs(), 1, [first, second], targets);
        Assert.Empty(OrganizationRuleHints.ConflictSummary(analysis.Dashboard(OrganizationPlanResult.Empty), "玩家背包"));
        var unrelated = Plan(analysis.RuleSet, targets, Fact(Bait + 1));
        Assert.Empty(OrganizationRuleHints.ConflictSummary(analysis.Dashboard(unrelated), "玩家背包"));
        var matched = analysis.Dashboard(Plan(analysis.RuleSet, targets, Fact()));
        Assert.Equal(1, matched.InventoryKinds);
        Assert.Equal(0, matched.ConfiguredOnlyKinds);
        Assert.Contains("本次预览有 1 种物品优先匹配规则 1", OrganizationRuleHints.RuleConflict(
            Assert.Single(matched.ByLowerRule[second.RuleId]), first.Name));
        Assert.Contains("本次预览中的物品", OrganizationRuleHints.ConfigurationHelp);
        Assert.Contains("配方版本、获取来源", OrganizationRuleHints.ConfigurationHelp);
        Assert.Contains("不影响保存规则或开始整理", OrganizationRuleHints.ConfigurationHelp);
    }
}
