using System.Text.Json;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;

namespace StockMate.OrganizationTests;

public sealed class WhitelistConsistencyTests
{
    private const string Default = BuiltInWhitelistGroups.DefaultGroupId;
    private const string FirstCharacter = "character-a";
    private const string SecondCharacter = "character-b";

    [Fact]
    public void CountsFollowGroupMembershipsAndManualOverrides()
    {
        var items = new ManualOverrideStore();
        var group = items.CreateGroup("材料").GroupId;
        Assert.Equal(0, items.GetGroupItemCount(group));
        items.SetVerdictOverride(1001, ManualVerdictOverride.ForceLowDifficulty);
        Assert.Equal(1, items.VerdictOverrideCount);
        items.AddRangeToGroup([1001, 1002, 1002], group);
        items.AddRangeToGroup([1001], Default);
        Assert.Equal(0, items.VerdictOverrideCount);
        Assert.Equal(2, items.ProtectedCount);
        Assert.Equal(1, items.GetGroupItemCount(Default));
        Assert.Equal(2, items.GetGroupItemCount(group));

        items.SetVerdictOverride(1002, ManualVerdictOverride.ForceHighDifficulty);
        items.DeleteGroup(group);
        Assert.Equal(0, items.GetGroupItemCount(group));
        Assert.Equal(1, items.ProtectedCount);
        Assert.Equal(1, items.VerdictOverrideCount);
        items.ClearAll();
        Assert.Equal(0, items.ProtectedCount);
        Assert.Equal(0, items.VerdictOverrideCount);
        Assert.Equal(0, items.GetGroupItemCount(Default));
    }

    [Fact]
    public void DeleteUpdatesAllCharactersIncludingDisabledAndHiddenSelections()
    {
        var rules = new RetainerOrganizationStore();
        var items = new ManualOverrideStore(organizationRules: rules);
        var removed = items.CreateGroup("药品").GroupId;
        var kept = items.CreateGroup("食物").GroupId;
        items.AddRangeToGroup([1001, 1002, 1003], removed);
        items.AddRangeToGroup([1001], kept);
        items.SetNote(1002, "留给公会");
        items.SetVerdictOverride(1002, ManualVerdictOverride.ForceHighDifficulty);

        var both = rules.AddRule(FirstCharacter, GroupRule(removed, kept));
        both.AssignedRetainerKeys = ["retainer-a"];
        var disabled = rules.AddRule(FirstCharacter, GroupRule(removed));
        disabled.Enabled = false;
        var hidden = rules.AddRule(SecondCharacter, GroupRule(removed));
        hidden.MaterialCategories = [MaterialCategoryGroup.Housing];
        var other = rules.AddRule(SecondCharacter, GroupRule(removed));
        other.RuleId = both.RuleId;
        other.AssignedRetainerKeys = ["retainer-b"];
        var untouched = rules.AddRule(SecondCharacter, GroupRule());
        var itemRevision = items.Revision;
        var ruleRevision = rules.Revision;

        var references = rules.GetWhitelistGroupReferences(removed).ToList();
        Assert.Equal([both, disabled, hidden, other], references.Select(r => r.Rule));
        Assert.Equal([FirstCharacter, FirstCharacter, SecondCharacter, SecondCharacter], references.Select(r => r.CharacterKey));
        Assert.Equal([0, 1, 0, 1], references.Select(r => r.Index));
        Assert.True(items.DeleteGroup(removed));
        Assert.False(items.DeleteGroup(removed));
        Assert.False(items.DeleteGroup(Default));
        Assert.Equal(ruleRevision + 1, rules.Revision);
        Assert.Equal(itemRevision + 1, items.Revision);
        Assert.Empty(rules.GetWhitelistGroupReferences(removed));
        Assert.Equal([kept], both.WhitelistGroupIds);
        Assert.Equal(["retainer-a"], both.AssignedRetainerKeys);
        Assert.Equal(["retainer-b"], other.AssignedRetainerKeys);
        Assert.False(disabled.Enabled);
        Assert.Equal(WhitelistMatchMode.None, disabled.WhitelistMode);
        Assert.Equal([MaterialCategoryGroup.Housing], hidden.MaterialCategories);
        Assert.Equal(WhitelistMatchMode.None, hidden.WhitelistMode);
        Assert.Equal(WhitelistMatchMode.None, other.WhitelistMode);
        Assert.Equal(WhitelistMatchMode.All, untouched.WhitelistMode);
        Assert.Equal([kept], items.GetItemGroupIds(1001));
        Assert.True(items.IsProtected(1001));
        Assert.False(items.IsProtected(1002));
        Assert.Equal("留给公会", items.Get(1002)!.Note);
        Assert.Equal(ManualVerdictOverride.ForceHighDifficulty, items.GetVerdictOverride(1002));
        Assert.Null(items.Get(1003));
        Assert.Equal("食物", both.FormatConditionSummary(resolveWhitelistGroupName: items.GetGroupName));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(both, Fact(items, 1001)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(other, Fact(items, 1001)));
    }

    [Fact]
    public void RemovingLastGroupKeepsUniversalFiltersFromMatchingEveryItemAfterReloadAndCopy()
    {
        var rules = new RetainerOrganizationStore();
        var items = new ManualOverrideStore(organizationRules: rules);
        var removed = items.CreateGroup("备料").GroupId;
        items.AddRangeToGroup([1001], removed);
        items.AddRangeToGroup([1002]);
        var rule = rules.AddRule(FirstCharacter, GroupRule(removed));
        rule.NameKeywords = "材料";
        rule.MinItemLevel = 100;
        rule.TargetItemIds = [1004];
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1001)));
        Assert.True(items.DeleteGroup(removed));

        var reloaded = new RetainerOrganizationStore(RoundTrip(rules.ExportDictionary()), items.ExportGroups());
        var restored = Assert.Single(reloaded.GetRules(FirstCharacter));
        var copy = reloaded.AddRule(FirstCharacter, restored);
        foreach (var candidate in new[] { rule, restored, copy })
        {
            Assert.Empty(candidate.WhitelistGroupIds);
            Assert.Contains("暂不匹配", candidate.FormatConditionSummary());
            Assert.False(RetainerOrganizationPlanner.MatchesRule(candidate, Fact(items, 1001)));
            Assert.False(RetainerOrganizationPlanner.MatchesRule(candidate, Fact(items, 1002)));
            Assert.False(RetainerOrganizationPlanner.MatchesRule(candidate, Fact(items, 1003) with
            {
                SpecialWeaponGroup = SpecialWeaponSeriesGroup.Ultimate,
            }));
            Assert.True(RetainerOrganizationPlanner.MatchesRule(candidate, Fact(items, 1004) with { ItemLevel = 1 }));
        }

        restored.WhitelistGroupIds.Add(Default);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(restored, Fact(items, 1002)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(copy, Fact(items, 1002)));
        copy.MaterialCategories.Add(MaterialCategoryGroup.Housing);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(copy, Fact(items, 1001) with { UiCategoryId = 57 }));
    }

    [Fact]
    public void ReorderedDefaultAndRenamedGroupsKeepTheirIdentityAndOrderOnReload()
    {
        var store = new ManualOverrideStore();
        var first = store.CreateGroup(" 装备 ").GroupId;
        var second = store.CreateGroup("i770").GroupId;
        Assert.True(store.RenameGroup(Default, "常用材料"));
        Assert.True(store.RenameGroup(first, "战斗装备"));
        Assert.True(store.MoveGroup(0, 2));
        var revision = store.Revision;
        Assert.False(store.RenameGroup(first, " I770 "));
        Assert.Equal(second, store.GetOrCreateGroupByName(" I770 ").GroupId);
        Assert.Equal(revision, store.Revision);

        var restored = new ManualOverrideStore(null, RoundTrip(store.ExportGroups()));
        Assert.Equal([first, second, Default], restored.Groups.Select(g => g.GroupId));
        Assert.Equal("常用材料", restored.DefaultGroup.Name);
        Assert.Equal("战斗装备", GroupRule(first).FormatConditionSummary(resolveWhitelistGroupName: restored.GetGroupName));
        Assert.True(restored.SetProtected(1001, true));
        Assert.Equal([Default], restored.GetItemGroupIds(1001));
        Assert.False(restored.DeleteGroup(Default));
        Assert.Equal([first, second, Default], ManualOverrideStore.NormalizeGroups(restored.Groups).Select(g => g.GroupId));
    }

    [Fact]
    public void AddingProtectedMaterialsToDefaultAndAppendingOnlyNotesBothRequireSaving()
    {
        var items = new ManualOverrideStore();
        var group = items.GetOrCreateGroupByName("爆发药").GroupId;
        items.SetNote(1001, "开荒");
        items.SetVerdictOverride(1001, ManualVerdictOverride.ForceHighDifficulty);
        var preset = items.AddRangeToGroup([1001, 1002, 1001, 0], group, "预设");
        Assert.Equal(2, preset.NewlyProtectedCount);
        Assert.Equal(2, preset.AddedToGroupCount);

        var revision = items.Revision;
        var recipe = items.AddRangeToGroup([1001, 1002, 1002, 0]);
        Assert.True(recipe.Changed);
        Assert.Equal(0, recipe.NewlyProtectedCount);
        Assert.Equal(2, recipe.AddedToGroupCount);
        Assert.Equal(revision + 1, items.Revision);

        var noteOnly = items.AddRangeToGroup([1001], Default, "配方");
        Assert.True(noteOnly.Changed);
        Assert.Equal(1, noteOnly.NotesUpdatedCount);
        Assert.Equal(0, noteOnly.AddedToGroupCount);
        Assert.Equal(1, noteOnly.AlreadyInGroupCount);
        Assert.False(items.AddRangeToGroup([1001], Default, "配方").Changed);
        Assert.Equal(revision + 2, items.Revision);

        var reloaded = new ManualOverrideStore(RoundTrip(items.ExportList()), RoundTrip(items.ExportGroups()));
        Assert.Equal([group, Default], reloaded.GetItemGroupIds(1001));
        Assert.Equal("开荒；预设；配方", reloaded.Get(1001)!.Note);
        Assert.Equal(ManualVerdictOverride.ForceHighDifficulty, reloaded.GetVerdictOverride(1001));
        Assert.Equal(2, reloaded.GetGroupItemCount(Default));
        Assert.Equal(2, reloaded.ProtectedCount);
    }

    [Fact]
    public void BatchChangesPreserveLongNotesAndOnlyAppendCompleteNewTags()
    {
        var store = new ManualOverrideStore();
        var longNote = new string('药', 118);
        store.SetNote(1001, longNote);
        Assert.False(store.CanAppendNote(1001, "预设"));
        var result = store.AddRangeToGroup([1001, 1002], Default, "预设");
        Assert.Equal(1, result.NotesUpdatedCount);
        Assert.Equal(longNote, store.Get(1001)!.Note);
        Assert.Equal("预设", store.Get(1002)!.Note);
        Assert.False(store.CanAppendNote(1002, "预设"));
        Assert.True(store.CanAppendNote(1002, "日常"));
        Assert.Equal(1, store.AddRangeToGroup([1002], Default, "日常").NotesUpdatedCount);
        Assert.Equal("预设；日常", store.Get(1002)!.Note);
    }

    [Fact]
    public void MissingDefinitionsPreserveExplicitProtectionButDeliberateDeletionDoesNotReprotect()
    {
        var store = new ManualOverrideStore([new() { ItemId = 1001, IsProtected = true, GroupIds = ["missing"] }]);
        Assert.Equal([Default], store.GetItemGroupIds(1001));
        var group = store.CreateGroup("装备");
        Assert.True(store.SetItemGroups(1001, [group.GroupId, "missing"]));
        Assert.Equal([group.GroupId], store.GetItemGroupIds(1001));
        store.SetNote(1001, "配方");
        Assert.True(store.DeleteGroup(group.GroupId));
        var restored = new ManualOverrideStore(RoundTrip(store.ExportList()), RoundTrip(store.ExportGroups()));
        Assert.False(restored.IsProtected(1001));
        Assert.Empty(restored.GetItemGroupIds(1001));
        Assert.Equal("配方", restored.Get(1001)!.Note);
    }

    [Fact]
    public void UnprotectAndEditVerdictRetainIndependentSettingsUntilExplicitlyCleared()
    {
        var items = new ManualOverrideStore();
        var group = items.CreateGroup("采集").GroupId;
        items.SetNote(1001, "保留备注");
        items.SetVerdictOverride(1001, ManualVerdictOverride.ForceLowDifficulty);
        Assert.True(items.SetItemGroups(1001, [group, group, Default]));
        Assert.Equal(ManualVerdictOverride.None, items.GetVerdictOverride(1001));
        Assert.False(items.SetVerdictOverride(1001, ManualVerdictOverride.ForceLowDifficulty));
        Assert.True(items.SetVerdictOverride(1001, ManualVerdictOverride.ForceHighDifficulty));
        Assert.False(items.SetItemGroups(1001, [Default, group]));
        Assert.Equal(1, items.RemoveRangeFromGroup([1001, 1001], group));
        Assert.True(items.IsProtected(1001));
        Assert.True(items.SetProtected(1001, false));
        Assert.Empty(items.GetItemGroupIds(1001));
        Assert.Equal(ManualVerdictOverride.ForceHighDifficulty, items.GetVerdictOverride(1001));
        items.AddRangeToGroup([1001, 1002], group);
        items.AddRangeToGroup([1001, 1002]);
        Assert.Equal(2, items.ClearAllProtection());
        Assert.Null(items.Get(1002));
        Assert.Equal(ManualVerdictOverride.ForceHighDifficulty, items.GetVerdictOverride(1001));
        Assert.True(items.SetVerdictOverride(1001, ManualVerdictOverride.None));
        Assert.Equal("保留备注", items.Get(1001)!.Note);
        Assert.True(items.SetNote(1001, ""));
        Assert.Null(items.Get(1001));
    }

    [Fact]
    public void EditorClearsEitherSelectionWithoutOptingIntoAllGroups()
    {
        var rule = GroupRule("raid", Default);
        rule.RemoveWhitelistGroups("raid");
        Assert.Equal([Default], rule.WhitelistGroupIds);
        rule.RemoveWhitelistGroups(Default);
        Assert.Equal(WhitelistMatchMode.None, rule.WhitelistMode);
        rule.SetSpecialWeaponSelection(true);
        Assert.Equal(WhitelistMatchMode.Selected, rule.WhitelistMode);
        rule.WhitelistGroupIds.AddRange(["raid", Default]);
        rule.RemoveWhitelistGroups();
        Assert.Equal(WhitelistMatchMode.Selected, rule.WhitelistMode);
        rule.SetSpecialWeaponSelection(false);
        Assert.Equal(WhitelistMatchMode.None, RoundTrip(rule).WhitelistMode);
        rule.RequireWhitelistSelection = false;
        Assert.Equal(WhitelistMatchMode.All, RoundTrip(rule).WhitelistMode);
    }

    [Fact]
    public void SpecialWeaponAutomaticProtectionSurvivesRemovalFromPersonalWhitelist()
    {
        var items = new ManualOverrideStore();
        var verdict = new VerdictResult(RuleVerdict.HighDifficulty, 50, [], [], []);
        var evaluation = new ItemEvaluationResult(verdict, false, verdict, null, false);
        var profile = new ItemKnowledgeProfile
        {
            ItemId = 1001,
            SpecialWeapon = new SpecialWeaponClassification(1001, 1, "series", "武器", SpecialWeaponSeriesGroup.Ultimate,
                1, "武器", "武器", 1, SpecialWeaponItemRole.MainWeapon, 1001),
        };
        AppliedManualResult Evaluate() =>
            ManualOverrideEvaluator.Apply(evaluation, profile, items.Get(1001), "武器", autoProtectSpecialWeapons: true);

        items.SetNote(1001, "收藏");
        items.SetVerdictOverride(1001, ManualVerdictOverride.ForceLowDifficulty);
        Assert.False(Evaluate().IsProtected);
        Assert.True(items.SetProtected(1001, true));
        Assert.False(Evaluate().IsAutoProtectedBySpecialWeapon);
        Assert.Equal(ManualVerdictOverride.None, items.GetVerdictOverride(1001));
        Assert.True(items.SetProtected(1001, false));
        Assert.True(Evaluate().IsAutoProtectedBySpecialWeapon);
        Assert.True(Evaluate().IsProtected);
        Assert.False(items.IsProtected(1001));
        Assert.False(ManualOverrideEvaluator.IsProtected(items.Get(1001), false));
        items.SetVerdictOverride(1001, ManualVerdictOverride.ForceLowDifficulty);
        Assert.False(Evaluate().IsProtected);
        Assert.Equal("收藏", Evaluate().ManualNote);
        Assert.Equal(RuleVerdict.LowDifficulty, Evaluate().EffectiveVerdict.Verdict);
    }

    [Fact]
    public void LoadingStaleReferencesKeepsValidGroupsAndNeverSubstitutesDefaultOrAll()
    {
        var items = new ManualOverrideStore(
            [new() { ItemId = 1001, GroupIds = ["gone", " keep ", "keep"], Note = "材料" }],
            [new() { GroupId = "keep", Name = "装备" }]);
        Assert.True(items.IsProtected(1001));
        Assert.Equal(["keep"], items.GetItemGroupIds(1001));
        items.SetProtected(1002, true);
        Assert.False(items.AddRangeToGroup([1003], "gone", "失效").Changed);
        Assert.Null(items.Get(1003));
        Assert.False(items.SetItemGroups(1001, ["gone"]));
        Assert.Equal(["keep"], items.GetItemGroupIds(1001));
        var stale = GroupRule("gone");
        var mixed = GroupRule("gone", " keep ", "keep", " ");
        var all = GroupRule();
        var blank = GroupRule(" ", null!);
        Assert.Equal("分组已失效", stale.FormatConditionSummary(resolveWhitelistGroupName: items.GetGroupName));

        var normalized = RetainerOrganizationStore.NormalizeDictionary(
            new() { [FirstCharacter] = [stale, mixed, all], [SecondCharacter] = [blank] },
            items.Groups);
        var restored = new RetainerOrganizationStore(RoundTrip(normalized), items.Groups);
        var first = restored.GetRules(FirstCharacter);
        Assert.Equal(WhitelistMatchMode.None, first[0].WhitelistMode);
        Assert.Equal(WhitelistMatchMode.None, Assert.Single(restored.GetRules(SecondCharacter)).WhitelistMode);
        Assert.False(RetainerOrganizationPlanner.MatchesRule(first[0], Fact(items, 1002)));
        Assert.DoesNotContain(BuiltInWhitelistGroups.DefaultGroupName, first[0].FormatConditionSummary(resolveWhitelistGroupName: items.GetGroupName));
        Assert.Equal(["keep"], first[1].WhitelistGroupIds);
        Assert.Equal("装备", first[1].FormatConditionSummary(resolveWhitelistGroupName: items.GetGroupName));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(first[1], Fact(items, 1001)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(first[1], Fact(items, 1002)));
        Assert.Equal(WhitelistMatchMode.All, first[2].WhitelistMode);
        Assert.True(RetainerOrganizationPlanner.MatchesRule(first[2], Fact(items, 1002)));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(first[2], Fact(items, 1003) with { SpecialWeaponGroup = SpecialWeaponSeriesGroup.Ultimate }));
        var conflict = Assert.Single(WhitelistRuleConflictDetector.FindConflicts(first, items));
        Assert.Equal([1001u], conflict.OverlappingItemIds);
        Assert.Equal(first[1].RuleId, conflict.HigherRuleId);
        Assert.Equal(first[2].RuleId, conflict.LowerRuleId);
    }

    [Fact]
    public void LegacyProtectionAndNoteFilterStillRequireBothConditions()
    {
        var entries = JsonSerializer.Deserialize<List<ManualItemOverrideEntry>>("""
            [
              { "ItemId": 1001, "IsProtected": true, "Note": "留作备料", "VerdictOverride": 1 },
              { "ItemId": 1002, "IsProtected": true },
              { "ItemId": 1003, "Note": "备料" }
            ]
            """);
        var old = JsonSerializer.Deserialize<RetainerOrganizationRule>("""
            { "ItemScope": 1, "RequireWhitelisted": true, "WhitelistNoteKeyword": " 备料 " }
            """)!;
        var items = new ManualOverrideStore(entries);
        var rule = RetainerOrganizationRule.Normalize(old, []);
        Assert.Equal([Default], items.GetItemGroupIds(1001));
        Assert.Equal(ManualVerdictOverride.None, items.GetVerdictOverride(1001));
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1001)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1002)));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1003)));
        var conflict = Assert.Single(WhitelistRuleConflictDetector.FindConflicts(
            [rule, GroupRule(Default)], items, resolveFact: id => Fact(items, id)));
        Assert.Equal([1001u], conflict.OverlappingItemIds);
        rule.RequireWhitelisted = false;
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1003)));
    }

    [Fact]
    public void DeletingOnlyGroupPreservesExplicitWeaponSeriesAndRole()
    {
        var rules = new RetainerOrganizationStore();
        var items = new ManualOverrideStore(organizationRules: rules);
        var group = items.CreateGroup("武器材料").GroupId;
        items.AddRangeToGroup([1001]);
        var rule = rules.AddRule(FirstCharacter, GroupRule(group));
        rule.IncludeSpecialWeapons = true;
        rule.SpecialWeaponGroups = [SpecialWeaponSeriesGroup.Ultimate];
        rule.SpecialWeaponRoles = [SpecialWeaponRuleRole.OriginalWeapon];
        Assert.True(items.DeleteGroup(group));
        var weapon = Fact(items, 1002) with
        {
            SpecialWeaponGroup = SpecialWeaponSeriesGroup.Ultimate,
            SpecialWeaponRole = SpecialWeaponItemRole.MainWeapon,
        };
        Assert.True(RetainerOrganizationPlanner.MatchesRule(rule, weapon));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, weapon with { SpecialWeaponRole = SpecialWeaponItemRole.Replica }));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, weapon with { SpecialWeaponGroup = SpecialWeaponSeriesGroup.CombatRelic }));
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, Fact(items, 1001)));
        Assert.Contains("特殊武器", rule.FormatConditionSummary());
        rule.IncludeSpecialWeapons = false;
        Assert.False(RetainerOrganizationPlanner.MatchesRule(rule, weapon));
    }

    [Fact]
    public void PreviewAndSelectedPlanUseTheSameRemainingGroupAndPriority()
    {
        var rules = new RetainerOrganizationStore();
        var items = new ManualOverrideStore(organizationRules: rules);
        var removed = items.CreateGroup("药品").GroupId;
        var kept = items.CreateGroup("食物").GroupId;
        items.AddRangeToGroup([1001, 1002], removed);
        items.AddRangeToGroup([1001], kept);
        items.AddRangeToGroup([1003]);
        var higher = rules.AddRule(FirstCharacter, GroupRule(removed));
        higher.AssignedRetainerKeys = ["a"];
        var lower = rules.AddRule(FirstCharacter, GroupRule(kept));
        lower.AssignedRetainerKeys = ["b"];
        var snapshot = new CharacterInventorySnapshot
        {
            CharacterKey = FirstCharacter,
            Containers =
            [
                new ContainerSnapshot
                {
                    ContainerKey = InventoryKeys.PlayerBag(1),
                    Scope = InventoryScope.PlayerBag,
                    Page = 1,
                    Items =
                    [
                        new() { ItemId = 1001, Quantity = 1, Slot = 0 },
                        new() { ItemId = 1002, Quantity = 1, Slot = 1 },
                        new() { ItemId = 1003, Quantity = 1, Slot = 2 },
                    ],
                },
            ],
        };
        OrganizationStorageTarget[] targets =
        [
            new("a", InventoryScope.Retainer, "一号仓库", 0, true, 175, 0, IsScannedThisSession: true),
            new("b", InventoryScope.Retainer, "二号仓库", 1, true, 175, 0, IsScannedThisSession: true),
        ];
        OrganizationPlanResult Plan(IReadOnlySet<string>? selected = null) =>
            RetainerOrganizationPlanner.BuildPlan(
                OrganizationSourceScopes.PlayerBag, rules.GetRules(FirstCharacter), snapshot, targets,
                id => Fact(items, id), selected, r => r.GetEffectiveTitle(resolveWhitelistGroupName: items.GetGroupName));

        var original = Plan();
        Assert.Equal(2, original.TotalActionableMoves);
        Assert.All(original.Moves, move => Assert.Equal("a", move.TargetRetainerKey));
        Assert.True(items.DeleteGroup(removed));
        var preview = Assert.Single(Plan().Moves);
        Assert.Equal(1001u, preview.ItemId);
        Assert.Equal("食物", preview.MatchedRuleName);
        Assert.Equal("b", preview.TargetRetainerKey);
        var selected = Assert.Single(Plan(new HashSet<string> { preview.EntryKey }).Moves);
        Assert.True(selected.CanExecute);
        Assert.Equal(lower.RuleId, selected.MatchedRuleId);
        Assert.Equal(preview.TargetRetainerKey, selected.TargetRetainerKey);
    }

    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private static RetainerOrganizationRule GroupRule(params string[] groupIds)
    {
        var rule = RetainerOrganizationRule.CreateNew();
        rule.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        rule.WhitelistGroupIds = [.. groupIds];
        return rule;
    }

    private static OrganizationItemFact Fact(ManualOverrideStore items, uint id) =>
        new(id, $"材料{id}", 1, 999, 48, true, MaterialUsageSummary.Empty, [], RuleVerdict.HighDifficulty,
            items.IsProtected(id), items.Get(id)?.Note ?? string.Empty, ItemLevel: 120,
            WhitelistGroupIds: items.GetItemGroupIds(id));
}
