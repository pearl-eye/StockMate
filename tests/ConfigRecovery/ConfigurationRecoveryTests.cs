using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using StockMate;
using StockMate.Knowledge;
using StockMate.Market;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using Xunit;

namespace StockMate.ConfigRecoveryTests;

public sealed class ConfigurationRecoveryTests : IDisposable
{
    private readonly string tempRoot;
    private readonly string primaryPath;
    private readonly string configDir;

    public ConfigurationRecoveryTests()
    {
        this.tempRoot = Path.Combine(Path.GetTempPath(), $"StockMateConfigRecovery_{Guid.NewGuid():N}");
        this.configDir = Path.Combine(this.tempRoot, "StockMate");
        Directory.CreateDirectory(this.tempRoot);
        Directory.CreateDirectory(this.configDir);
        this.primaryPath = Path.Combine(this.tempRoot, "StockMate.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.tempRoot))
            {
                Directory.Delete(this.tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    private ConfigurationStore CreateStore(List<string>? warnings = null) =>
        new(this.primaryPath, this.configDir, msg => warnings?.Add(msg), retryDelayMs: 5);

    [Fact]
    public void FirstInstall_CreatesDefaultConfigAndPersistsPrimaryAndDirectoryBackup()
    {
        var store = this.CreateStore();

        var loaded = store.Load();
        Assert.Equal(ConfigurationLoadStatus.FirstInstall, store.LastLoadResult.Status);
        Assert.False(store.IsAutomaticOverwriteBlocked);
        Assert.Equal(RulePolicy.CurrentVersion, loaded.Version);
        Assert.Single(loaded.WhitelistGroups, g => g.IsDefault);

        // 首次安装启动保存应落盘主文件与目录备份
        Assert.True(store.Save(loaded, userInitiated: false));
        Assert.True(File.Exists(this.primaryPath));
        Assert.True(File.Exists(store.DirectoryBackupPath));
        Assert.False(File.Exists(store.SiblingBackupPath));

        // 紧接着无变化再次自动保存应跳过写入
        Assert.False(store.Save(loaded, userInitiated: false));
    }

    [Fact]
    public void ConsecutiveSavesAThenB_PrimaryCorrupt_RecoversNewerBNotOlderA_AndPreservesBackups()
    {
        var store = this.CreateStore();

        // 连续保存配置 A，再保存配置 B
        var configA = BuildSampleConfig("组A", [1001u], "规则A", "retA");
        Assert.True(store.Save(configA, userInitiated: true));

        var configB = BuildSampleConfig("组B", [1001u, 2002u], "规则B", "retB");
        Assert.True(store.Save(configB, userInitiated: true));

        // 此时主文件与 config.backup.json 为 B，同目录 .bak 为 A
        Assert.True(File.Exists(store.SiblingBackupPath));
        Assert.True(File.Exists(store.DirectoryBackupPath));

        // 模拟主文件损坏
        File.WriteAllText(this.primaryPath, "{ corrupted primary json !!!", Encoding.UTF8);

        var warnings = new List<string>();
        var reloadedStore = this.CreateStore(warnings);
        var recovered = reloadedStore.Load();

        // 必须优先恢复较新的 B（config.backup.json），绝不回退到较旧的 A（.bak）
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reloadedStore.LastLoadResult.Status);
        Assert.False(reloadedStore.IsAutomaticOverwriteBlocked);
        Assert.Contains(recovered.WhitelistGroups, g => g.Name == "组B");
        Assert.Contains(recovered.ManualOverrides, e => e.ItemId == 2002u && e.IsProtected);
        Assert.Equal("规则B", Assert.Single(recovered.OrganizationRulesByCharacter["char01"]).Name);

        // 损坏原件必须被归档保留
        var corruptArchives = Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*");
        Assert.NotEmpty(corruptArchives);

        // 启动自动保存应修复主文件为 B，同时保持 config.backup.json 为 B，且不把损坏主文件拷进 .bak
        Assert.True(reloadedStore.Save(recovered, userInitiated: false));

        var verifyStore = this.CreateStore();
        var afterRestart = verifyStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, verifyStore.LastLoadResult.Status);
        Assert.Contains(afterRestart.ManualOverrides, e => e.ItemId == 2002u);
        Assert.Equal("规则B", Assert.Single(afterRestart.OrganizationRulesByCharacter["char01"]).Name);

        // .bak 仍然保持干净可读的 A，没有被损坏主文件污染
        var bakRaw = File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8);
        Assert.Contains("规则A", bakRaw);
        Assert.DoesNotContain("corrupted primary", bakRaw);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Unknown\":{\"ManualOverrides\":[]}}")]
    public void PrimaryWithoutConfigurationFields_RecoversAndKeepsValidBackup(string json)
    {
        var store = this.CreateStore();
        Assert.True(store.Save(BuildSampleConfig("原分组", [1001u], "原规则", "retA")));
        File.WriteAllText(this.primaryPath, json, Encoding.UTF8);

        var reader = this.CreateStore();
        var recovered = reader.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reader.LastLoadResult.Status);
        Assert.Equal(ConfigurationLoadSource.DirectoryBackup, reader.LastLoadResult.Source);
        Assert.Equal("原规则", Assert.Single(recovered.OrganizationRulesByCharacter["char01"]).Name);
        Assert.True(reader.Save(recovered, userInitiated: false));
        Assert.False(File.Exists(reader.SiblingBackupPath));
        Assert.Contains(this.CreateStore().Load().ManualOverrides, e => e.ItemId == 1001u && e.IsProtected);
    }

    [Fact]
    public void KnownFieldWithDifferentCasingAndUnknownFields_StillLoadsPrimary()
    {
        File.WriteAllText(this.primaryPath, """{"unknown":true,"themeMode":2}""", Encoding.UTF8);
        var store = this.CreateStore();
        Assert.Equal(UiThemeMode.LightParchment, store.Load().ThemeMode);
        Assert.Equal(ConfigurationLoadSource.Primary, store.LastLoadResult.Source);
    }

    [Theory]
    [InlineData(ConfigurationLoadSource.DirectoryBackup)]
    [InlineData(ConfigurationLoadSource.SiblingBackup)]
    public void OnlyLegacyBackup_ArchivesOriginalBeforeSavingMigration(ConfigurationLoadSource source)
    {
        var store = this.CreateStore();
        var path = source == ConfigurationLoadSource.DirectoryBackup ? store.DirectoryBackupPath : store.SiblingBackupPath;
        File.WriteAllText(path, """{"Version":1,"ManualOverrides":[{"ItemId":1001,"IsProtected":true}]}""", Encoding.UTF8);
        var original = File.ReadAllBytes(path);

        var recovered = store.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, store.LastLoadResult.Status);
        Assert.Equal(source, store.LastLoadResult.Source);
        var archive = store.LastLoadResult.PreMigrationBackupPath;
        Assert.NotNull(archive);
        Assert.Equal(original, File.ReadAllBytes(archive));
        Assert.True(store.Save(recovered, userInitiated: false));
        Assert.Equal(original, File.ReadAllBytes(archive));
        Assert.Contains(this.CreateStore().Load().ManualOverrides, e => e.ItemId == 1001u && e.IsProtected);
    }

    [Fact]
    public void LegacyAThenBWithoutSaveSequence_SameTimestamp_PrimaryCorrupt_RecoversNewerB()
    {
        // 模拟旧版插件写出的无 SaveSequence / 无 SavedAtUtc 备份，且时间戳完全一致
        var configA = BuildSampleConfig("旧版组A", [1001u], "旧版规则A", "retA");
        configA.SaveSequence = 0;
        configA.SavedAtUtc = default;
        var configB = BuildSampleConfig("旧版组B", [1001u, 2002u], "旧版规则B", "retB");
        configB.SaveSequence = 0;
        configB.SavedAtUtc = default;

        var jsonA = JsonConvert.SerializeObject(configA, Formatting.Indented);
        var jsonB = JsonConvert.SerializeObject(configB, Formatting.Indented);

        File.WriteAllText(this.primaryPath, "<<<corrupt>>>", Encoding.UTF8);
        var store = this.CreateStore();
        File.WriteAllText(store.SiblingBackupPath, jsonA, Encoding.UTF8);
        File.WriteAllText(store.DirectoryBackupPath, jsonB, Encoding.UTF8);

        var sameTime = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(store.SiblingBackupPath, sameTime);
        File.SetLastWriteTimeUtc(store.DirectoryBackupPath, sameTime);

        var recovered = store.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, store.LastLoadResult.Status);
        Assert.Contains(recovered.ManualOverrides, e => e.ItemId == 2002u);
        Assert.Equal("旧版规则B", Assert.Single(recovered.OrganizationRulesByCharacter["char01"]).Name);
    }

    [Fact]
    public void SiblingBackupStrictlyNewerThanDirectoryBackup_PrimaryCorrupt_RecoversNewerSibling()
    {
        var store = this.CreateStore();
        var older = BuildSampleConfig("旧目录备份", [1001u], "旧规则", "retA");
        older.SaveSequence = 3;
        older.SavedAtUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        var newer = BuildSampleConfig("新同目录备份", [1001u, 3003u], "新规则", "retC");
        newer.SaveSequence = 5;
        newer.SavedAtUtc = new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc);

        File.WriteAllText(this.primaryPath, "{ invalid", Encoding.UTF8);
        File.WriteAllText(store.DirectoryBackupPath, JsonConvert.SerializeObject(older, Formatting.Indented), Encoding.UTF8);
        File.WriteAllText(store.SiblingBackupPath, JsonConvert.SerializeObject(newer, Formatting.Indented), Encoding.UTF8);

        var recovered = store.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, store.LastLoadResult.Status);
        Assert.Contains(recovered.ManualOverrides, e => e.ItemId == 3003u);
        Assert.Equal("新规则", Assert.Single(recovered.OrganizationRulesByCharacter["char01"]).Name);
    }

    [Fact]
    public void PartialFieldDeserializationFailure_RecoversCompleteCleanBackupInsteadOfOverwritingIt()
    {
        var store = this.CreateStore();
        var healthy = BuildSampleConfig("爆发药", [1001u, 1002u], "7.x 材料仓", "ret01");
        Assert.True(store.Save(healthy, userInitiated: true));

        // 构造主文件部分字段损坏：白名单完整，但 OrganizationRulesByCharacter 类型错误
        var brokenJson = """
        {
          "Version": 3,
          "RulePolicyVersion": 3,
          "SaveSequence": 99,
          "WhitelistGroups": [
            { "GroupId": "default", "Name": "默认白名单" },
            { "GroupId": "wlg_pot", "Name": "爆发药" }
          ],
          "ManualOverrides": [
            { "ItemId": 1001, "IsProtected": true, "GroupIds": ["wlg_pot"], "Note": "保留" }
          ],
          "OrganizationRulesByCharacter": "THIS_IS_CORRUPTED_NOT_A_DICTIONARY"
        }
        """;
        File.WriteAllText(this.primaryPath, brokenJson, Encoding.UTF8);

        var reloadStore = this.CreateStore();
        var recovered = reloadStore.Load();

        // 完整备份（0 错误）必须胜过部分字段损坏的主文件，完整分仓规则不能丢失
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reloadStore.LastLoadResult.Status);
        Assert.True(recovered.OrganizationRulesByCharacter.TryGetValue("char01", out var rules));
        Assert.Equal("7.x 材料仓", Assert.Single(rules).Name);
        Assert.Equal(2, recovered.ManualOverrides.Count);

        // 损坏的主文件已归档，启动和卸载自动保存不会破坏健康备份
        Assert.NotEmpty(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));
        Assert.True(reloadStore.Save(recovered, userInitiated: false));
        Assert.False(reloadStore.Save(recovered, userInitiated: false)); // 卸载无变化不重复写
    }

    [Fact]
    public void PartialFieldDeserializationFailure_NoCleanBackup_SalvagesReadableFieldsAndBlocksAutoOverwrite()
    {
        // 主文件部分字段损坏，且没有任何备份
        var brokenJson = """
        {
          "Version": 3,
          "RulePolicyVersion": 3,
          "ManualOverrides": [
            { "ItemId": 5106, "IsProtected": true, "Note": "重要矿石" }
          ],
          "OrganizationRulesByCharacter": "BROKEN_ORG_RULES"
        }
        """;
        File.WriteAllText(this.primaryPath, brokenJson, Encoding.UTF8);

        var store = this.CreateStore();
        var salvaged = store.Load();

        Assert.Equal(ConfigurationLoadStatus.PartialSalvageProtected, store.LastLoadResult.Status);
        Assert.True(store.IsAutomaticOverwriteBlocked);
        Assert.Single(salvaged.ManualOverrides, e => e.ItemId == 5106u && e.IsProtected && e.Note == "重要矿石");
        Assert.NotEmpty(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));

        // 启动与卸载自动保存均被阻止，原始文件不会被覆盖
        Assert.False(store.Save(salvaged, userInitiated: false));
        Assert.Contains("BROKEN_ORG_RULES", File.ReadAllText(this.primaryPath, Encoding.UTF8));
        Assert.False(File.Exists(store.DirectoryBackupPath));
    }

    [Fact]
    public void TruncatedJsonSyntaxError_TreatedAsCorruptAndRecoversCleanBackup()
    {
        var store = this.CreateStore();
        var healthy = BuildSampleConfig("绿装组", [44001u], "绿装仓", "ret02");
        Assert.True(store.Save(healthy, userInitiated: true));

        // 模拟写入中断导致 JSON 在半截截断
        var fullJson = File.ReadAllText(this.primaryPath, Encoding.UTF8);
        var truncated = fullJson[..(fullJson.Length / 2)];
        File.WriteAllText(this.primaryPath, truncated, Encoding.UTF8);

        var reloadStore = this.CreateStore();
        var recovered = reloadStore.Load();

        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reloadStore.LastLoadResult.Status);
        Assert.Single(recovered.OrganizationRulesByCharacter["char01"], r => r.Name == "绿装仓");
        Assert.Contains(recovered.ManualOverrides, e => e.ItemId == 44001u);
    }

    [Fact]
    public void PrimaryCorruptAndNoBackups_ArchivesCorruptFileAndBlocksAutomaticOverwriteUntilUserSaves()
    {
        File.WriteAllText(this.primaryPath, "not valid json at all", Encoding.UTF8);

        var store = this.CreateStore();
        var fallback = store.Load();

        Assert.Equal(ConfigurationLoadStatus.CorruptFallbackProtected, store.LastLoadResult.Status);
        Assert.True(store.IsAutomaticOverwriteBlocked);
        Assert.NotEmpty(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));

        // 自动保存被拦截
        Assert.False(store.Save(fallback, userInitiated: false));
        Assert.Equal("not valid json at all", File.ReadAllText(this.primaryPath, Encoding.UTF8));

        // 用户主动修改并保存后解除保护，且不把损坏主文件拷进 .bak
        var wl = fallback.CreateManualOverrides();
        wl.SetProtected(8888u, true);
        fallback.ApplyManualOverrides(wl);
        Assert.True(store.Save(fallback, userInitiated: true));
        Assert.False(store.IsAutomaticOverwriteBlocked);
        Assert.False(File.Exists(store.SiblingBackupPath));

        var verify = this.CreateStore().Load();
        Assert.Single(verify.ManualOverrides, e => e.ItemId == 8888u && e.IsProtected);
    }

    [Fact]
    public void PrimaryLockedByOtherProcess_DoesNotArchiveAsCorrupt_RecoversBackupInProtectedMode()
    {
        var store = this.CreateStore();
        var healthy = BuildSampleConfig("锁定测试组", [7777u], "锁定规则", "retLock");
        Assert.True(store.Save(healthy, userInitiated: true));

        // 独占锁定主配置文件
        using var exclusiveLock = new FileStream(this.primaryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var lockedStore = this.CreateStore();
        var recovered = lockedStore.Load();

        Assert.Equal(ConfigurationLoadStatus.RecoveredWhilePrimaryLocked, lockedStore.LastLoadResult.Status);
        Assert.True(lockedStore.IsAutomaticOverwriteBlocked);
        Assert.Empty(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));
        Assert.Contains(recovered.ManualOverrides, e => e.ItemId == 7777u);
        Assert.Single(recovered.OrganizationRulesByCharacter["char01"], r => r.Name == "锁定规则");

        // 保护模式下自动保存（启动/卸载）不会覆盖健康备份
        Assert.False(lockedStore.Save(new Configuration(), userInitiated: false));
    }

    [Fact]
    public void PrimaryLockedAndNoBackup_BlocksAutomaticOverwriteAndDoesNotArchiveAsCorrupt()
    {
        File.WriteAllText(this.primaryPath, JsonConvert.SerializeObject(BuildSampleConfig("仅主文件", [6666u], "唯一规则", "ret1")), Encoding.UTF8);

        using var exclusiveLock = new FileStream(this.primaryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var store = this.CreateStore();
        var loaded = store.Load();

        Assert.Equal(ConfigurationLoadStatus.LockedFallbackProtected, store.LastLoadResult.Status);
        Assert.True(store.IsAutomaticOverwriteBlocked);
        Assert.Empty(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));
        Assert.False(store.Save(loaded, userInitiated: false));
    }

    [Fact]
    public void AutomaticSavePerDomainGuard_IndependentlyProtectsEachUserDataDomain()
    {
        var store = this.CreateStore();
        var baseline = BuildSampleConfig("爆发药组", [1001u, 1002u], "7.x 规则", "retA");
        var policy = baseline.CreatePolicy();
        policy.TrySetWeight(AcquisitionSourceType.TimedGathering, 9.5);
        baseline.ApplyPolicy(policy);
        Assert.True(store.Save(baseline, userInitiated: true));

        // 1) 白名单完好，但分仓规则意外清空 -> 自动保存必须拦截
        var missingOrg = CloneViaJson(baseline);
        missingOrg.OrganizationRulesByCharacter.Clear();
        Assert.False(store.Save(missingOrg, userInitiated: false));

        // 2) 分仓规则完好，但白名单条目意外清空 -> 自动保存必须拦截
        var missingWhitelist = CloneViaJson(baseline);
        missingWhitelist.ManualOverrides.Clear();
        Assert.False(store.Save(missingWhitelist, userInitiated: false));

        // 3) 分仓规则完好，白名单条目仍在默认组，但自定义白名单分组意外丢失 -> 自动保存必须拦截
        var missingGroups = CloneViaJson(baseline);
        missingGroups.WhitelistGroups = [new WhitelistGroupDefinition { GroupId = BuiltInWhitelistGroups.DefaultGroupId, Name = BuiltInWhitelistGroups.DefaultGroupName }];
        Assert.False(store.Save(missingGroups, userInitiated: false));

        // 4) 分仓规则条目还在，但雇员绑定全部意外清空 -> 自动保存必须拦截
        var missingBindings = CloneViaJson(baseline);
        missingBindings.OrganizationRulesByCharacter["char01"][0].AssignedRetainerKeys.Clear();
        Assert.False(store.Save(missingBindings, userInitiated: false));

        // 5) 其余数据完好，但自定义来源策略意外重置为默认 -> 自动保存必须拦截
        var resetPolicy = CloneViaJson(baseline);
        resetPolicy.ResetRulePolicyToDefaults();
        Assert.False(store.Save(resetPolicy, userInitiated: false));

        // 验证磁盘上所有原始数据均完好无损
        var reloaded = this.CreateStore().Load();
        Assert.Equal(2, reloaded.ManualOverrides.Count);
        Assert.Contains(reloaded.WhitelistGroups, g => g.Name == "爆发药组");
        Assert.Equal(["retA"], Assert.Single(reloaded.OrganizationRulesByCharacter["char01"]).AssignedRetainerKeys);
        Assert.Equal(9.5, reloaded.Rules.Single(r => r.Type == AcquisitionSourceType.TimedGathering).Weight);
    }

    [Fact]
    public void UserInitiatedClearAndReset_SucceedsAndKeepsPreviousCleanConfigInSiblingBackup()
    {
        var store = this.CreateStore();
        var original = BuildSampleConfig("待清空组", [1001u, 1002u], "待删除规则", "retA");
        var policy = original.CreatePolicy();
        policy.TrySetWeight(AcquisitionSourceType.TimedGathering, 8.5);
        original.ApplyPolicy(policy);
        Assert.True(store.Save(original, userInitiated: true));

        // 用户主动清空白名单、删除自定义组、删除分仓规则并重置默认策略
        var cleared = CloneViaJson(original);
        var wlStore = cleared.CreateManualOverrides();
        wlStore.ClearAll();
        foreach (var g in wlStore.Groups.Where(g => !g.IsDefault).ToList())
        {
            wlStore.DeleteGroup(g.GroupId);
        }

        cleared.ApplyManualOverrides(wlStore);
        cleared.OrganizationRulesByCharacter.Clear();
        cleared.ResetRulePolicyToDefaults();

        Assert.True(store.Save(cleared, userInitiated: true));

        // 重新加载后确认用户主动清空生效
        var verifyStore = this.CreateStore();
        var afterClear = verifyStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, verifyStore.LastLoadResult.Status);
        Assert.Empty(afterClear.ManualOverrides);
        Assert.Single(afterClear.WhitelistGroups, g => g.IsDefault);
        Assert.Empty(afterClear.OrganizationRulesByCharacter);
        Assert.Equal(RulePolicy.GetDefaultWeight(AcquisitionSourceType.TimedGathering),
            afterClear.Rules.Single(r => r.Type == AcquisitionSourceType.TimedGathering).Weight);

        // 同时同目录 .bak 仍保留清空前的最后一份完整配置供手动找回
        var bakContent = File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8);
        Assert.Contains("待删除规则", bakContent);
        Assert.Contains("待清空组", bakContent);
    }

    [Fact]
    public void DuplicateSavesWithoutChanges_SkipRedundantWritesAndPreservePreviousSiblingBackup()
    {
        var store = this.CreateStore();
        var configA = BuildSampleConfig("版本A", [1001u], "规则A", "retA");
        Assert.True(store.Save(configA, userInitiated: true));

        var configB = BuildSampleConfig("版本B", [1001u, 2002u], "规则B", "retB");
        Assert.True(store.Save(configB, userInitiated: true));

        var seqAfterB = configB.SaveSequence;
        var primaryWriteTime = File.GetLastWriteTimeUtc(this.primaryPath);
        var bakBefore = File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8);
        Assert.Contains("规则A", bakBefore);

        Thread.Sleep(25);

        // 无论运行中重复点击保存、还是启动/卸载自动保存，内容无变化时都不应重复落盘或覆盖 .bak
        Assert.False(store.Save(configB, userInitiated: true));
        Assert.False(store.Save(configB, userInitiated: false));
        Assert.Equal(seqAfterB, configB.SaveSequence);
        Assert.Equal(primaryWriteTime, File.GetLastWriteTimeUtc(this.primaryPath));
        Assert.Equal(bakBefore, File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8));

        // 重新加载正常配置后，启动自动保存和卸载自动保存都应跳过写入
        var freshStore = this.CreateStore();
        var loaded = freshStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, freshStore.LastLoadResult.Status);
        Assert.False(freshStore.Save(loaded, userInitiated: false));
        Assert.Equal(bakBefore, File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8));
    }

    [Fact]
    public void MissingDirectoryBackupOnHealthyPrimary_HealsDirectoryBackupWithoutRotatingSiblingBackup()
    {
        var store = this.CreateStore();
        var configA = BuildSampleConfig("旧A", [1001u], "规则A", "retA");
        Assert.True(store.Save(configA, userInitiated: true));
        var configB = BuildSampleConfig("新B", [1001u, 2002u], "规则B", "retB");
        Assert.True(store.Save(configB, userInitiated: true));

        // 模拟目录备份被误删，但主文件健康
        File.Delete(store.DirectoryBackupPath);
        var bakBefore = File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8);

        var reloadStore = this.CreateStore();
        var loaded = reloadStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, reloadStore.LastLoadResult.Status);

        // 自动保存应仅补齐 config.backup.json，不旋转覆盖 .bak
        Assert.True(reloadStore.Save(loaded, userInitiated: false));
        Assert.True(File.Exists(store.DirectoryBackupPath));
        Assert.Equal(bakBefore, File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8));
        Assert.False(reloadStore.Save(loaded, userInitiated: false));
    }

    [Fact]
    public void LegacyV1Upgrade_MigratesPolicyWhitelistOrgRulesAndUserSettings_AndArchivesPreMigrationCopy()
    {
        // 真实模拟老版本（v1，缺少 RulePolicyVersion、WhitelistGroups、GroupIds、RuleVersion）配置文件
        const string legacyV1Json = """
        {
          "Version": 1,
          "ThemeMode": 2,
          "UiEngine": 0,
          "NativeWindowStyle": 1,
          "AutoProtectSpecialWeapons": false,
          "SpecialWeaponLinearProgress": false,
          "RecipeNoteX": 320.5,
          "RecipeNoteY": 180.25,
          "UiFont": {
            "FontPath": "C:\\Windows\\Fonts\\msyh.ttc",
            "ScalePercent": 115
          },
          "BellQuickBar": {
            "Mode": 3,
            "X": 400.0,
            "Y": 220.0
          },
          "Market": {
            "Enabled": true,
            "PrimaryScope": 1,
            "HighMarketPromoteMinUnitPrice": 3500
          },
          "Rules": [
            { "Type": 0, "Tier": 0, "Weight": 1.0 },
            { "Type": 1, "Tier": 0, "Weight": 1.0 },
            { "Type": 2, "Tier": 1, "Weight": 6.5 },
            { "Type": 3, "Tier": 1, "Weight": 3.5 },
            { "Type": 4, "Tier": 0, "Weight": 1.5 }
          ],
          "ManualOverrides": [
            { "ItemId": 5106, "IsProtected": true, "VerdictOverride": 2, "Note": "宫廷主材" },
            { "ItemId": 5107, "IsProtected": false, "VerdictOverride": 1, "Note": "可随便卖" }
          ],
          "OrganizationRulesByCharacter": {
            "char_legacy_01": [
              {
                "RuleId": "legacy_r1",
                "Name": "7.x 限时金属",
                "Enabled": true,
                "AssignedRetainerKeys": ["ret_001", "ret_002"],
                "ExpansionBands": [7],
                "ExpansionMode": 0,
                "Sources": [2],
                "MaterialCategories": [1, 6],
                "RequireWhitelisted": true,
                "WhitelistNoteKeyword": "宫廷"
              }
            ]
          }
        }
        """;

        File.WriteAllText(this.primaryPath, legacyV1Json, Encoding.UTF8);

        var store = this.CreateStore();
        var migrated = store.Load();

        Assert.Equal(ConfigurationLoadStatus.MigratedPrimary, store.LastLoadResult.Status);
        Assert.False(store.IsAutomaticOverwriteBlocked);

        // 1) 必须留下迁移前原件归档
        var preMigrationArchives = Directory.GetFiles(this.configDir, "config.pre-migration-v1-*.json");
        Assert.Single(preMigrationArchives);
        Assert.Contains("\"Version\": 1", File.ReadAllText(preMigrationArchives[0], Encoding.UTF8));

        // 2) 来源策略升级：用户自定义权重和档位保留，v1 缺失的新来源 5..9 进入 Unconfigured 档不静默改变结论
        Assert.Equal(RulePolicy.CurrentVersion, migrated.Version);
        Assert.Equal(RulePolicy.CurrentVersion, migrated.RulePolicyVersion);
        Assert.Equal(6.5, migrated.Rules.Single(r => r.Type == AcquisitionSourceType.TimedGathering).Weight);
        Assert.Equal(RuleTier.LowShortcut, migrated.Rules.Single(r => r.Type == AcquisitionSourceType.MonsterDrop).Tier);
        Assert.Equal(1.5, migrated.Rules.Single(r => r.Type == AcquisitionSourceType.MonsterDrop).Weight);
        Assert.Equal(RuleTier.Unconfigured, migrated.Rules.Single(r => r.Type == AcquisitionSourceType.SubmarineAirship).Tier);
        Assert.Equal(RuleTier.Unconfigured, migrated.Rules.Single(r => r.Type == AcquisitionSourceType.Gardening).Tier);

        // 3) 白名单与手动标记无损迁移至默认白名单组
        Assert.Single(migrated.WhitelistGroups, g => g.IsDefault);
        var protectedItem = Assert.Single(migrated.ManualOverrides, e => e.ItemId == 5106u);
        Assert.True(protectedItem.IsProtected);
        Assert.Equal([BuiltInWhitelistGroups.DefaultGroupId], protectedItem.GroupIds);
        Assert.Equal(ManualVerdictOverride.ForceHighDifficulty, protectedItem.VerdictOverride);
        Assert.Equal("宫廷主材", protectedItem.Note);

        var forceLowItem = Assert.Single(migrated.ManualOverrides, e => e.ItemId == 5107u);
        Assert.False(forceLowItem.IsProtected);
        Assert.Empty(forceLowItem.GroupIds);
        Assert.Equal(ManualVerdictOverride.ForceLowDifficulty, forceLowItem.VerdictOverride);
        Assert.Equal("可随便卖", forceLowItem.Note);

        // 4) 分仓规则、雇员绑定与旧条件无损迁移至 v2
        var orgRule = Assert.Single(migrated.OrganizationRulesByCharacter["char_legacy_01"]);
        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, orgRule.RuleVersion);
        Assert.True(orgRule.IncludeCraftingMaterials);
        Assert.Equal(["ret_001", "ret_002"], orgRule.AssignedRetainerKeys);
        Assert.Contains(48u, orgRule.CraftingSubCategoryIds);
        Assert.Contains(49u, orgRule.CraftingSubCategoryIds);
        Assert.Contains(ItemSpecialSubtype.CraftingMiscellanyMaterial, orgRule.CraftingSpecialSubtypes);
        Assert.True(orgRule.RequireWhitelisted);
        Assert.Equal("宫廷", orgRule.WhitelistNoteKeyword);

        // 5) 界面与功能用户设置全部保留
        Assert.Equal(UiThemeMode.LightParchment, migrated.ThemeMode);
        Assert.Equal(UiRenderEngine.ImGui, migrated.UiEngine);
        Assert.Equal(NativeWindowStylePreset.Island, migrated.NativeWindowStyle);
        Assert.False(migrated.AutoProtectSpecialWeapons);
        Assert.False(migrated.SpecialWeaponLinearProgress);
        Assert.Equal(320.5f, migrated.RecipeNoteX);
        Assert.Equal(180.25f, migrated.RecipeNoteY);
        Assert.Equal(115, migrated.UiFont.ScalePercent);
        Assert.Equal(BellQuickBarDockMode.Free, migrated.BellQuickBar.Mode);
        Assert.True(migrated.Market.Enabled);
        Assert.Equal(MarketPrimaryScope.HomeWorld, migrated.Market.PrimaryScope);
        Assert.Equal(3500, migrated.Market.HighMarketPromoteMinUnitPrice);

        // 6) 启动自动保存落盘迁移结果后，再次启动应直接命中 LoadedPrimary 且不再重复写入
        Assert.True(store.Save(migrated, userInitiated: false));
        var secondStore = this.CreateStore();
        var secondLoaded = secondStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, secondStore.LastLoadResult.Status);
        Assert.False(secondStore.Save(secondLoaded, userInitiated: false));
    }

    [Fact]
    public void PrimaryDeleted_RecoversNewestCleanBackupAndRebuildsPrimary()
    {
        var store = this.CreateStore();
        Assert.True(store.Save(BuildSampleConfig("旧A", [1001u], "规则A", "retA"), userInitiated: true));
        Assert.True(store.Save(BuildSampleConfig("新B", [1001u, 2002u], "规则B", "retB"), userInitiated: true));

        File.Delete(this.primaryPath);

        var reloadStore = this.CreateStore();
        var recovered = reloadStore.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reloadStore.LastLoadResult.Status);
        Assert.Equal("规则B", Assert.Single(recovered.OrganizationRulesByCharacter["char01"]).Name);
        Assert.True(reloadStore.Save(recovered, userInitiated: false));
        Assert.True(File.Exists(this.primaryPath));
    }

    [Fact]
    public void UserDeletesGroupThenPrimaryCorrupt_HealsPrimaryFromNewerBackupWithoutFalseGuardBlock()
    {
        var store = this.CreateStore();
        var withGroup = BuildSampleConfig("临时组", [1001u], "固定规则", "retA");
        var rule = Assert.Single(withGroup.OrganizationRulesByCharacter["char01"]);
        rule.MaterialCategories = [MaterialCategoryGroup.WhitelistBundle];
        rule.WhitelistGroupIds = [Assert.Single(withGroup.WhitelistGroups, g => !g.IsDefault).GroupId];
        Assert.True(store.Save(withGroup, userInitiated: true));

        // 用户主动删除自定义分组并把物品改入默认白名单，保存为新版本 B（此时 .bak 仍含旧的「临时组」）
        var afterDelete = CloneViaJson(withGroup);
        var organization = afterDelete.CreateOrganizationStore();
        var wl = afterDelete.CreateManualOverrides(organization);
        foreach (var g in wl.Groups.Where(g => !g.IsDefault).ToList())
        {
            wl.DeleteGroup(g.GroupId);
        }

        wl.SetProtected(1001u, true);
        afterDelete.ApplyManualOverrides(wl);
        afterDelete.ApplyOrganizationRules(organization);
        Assert.True(store.Save(afterDelete, userInitiated: true));

        // 主文件损坏，从较新的目录备份 B 恢复并自动自愈主文件时，不应被较旧 .bak 中的已删除分组误拦截
        File.WriteAllText(this.primaryPath, "{ corrupt }", Encoding.UTF8);

        var reloadStore = this.CreateStore();
        var recovered = reloadStore.Load();
        Assert.Equal(ConfigurationLoadStatus.RecoveredFromBackup, reloadStore.LastLoadResult.Status);
        Assert.Single(recovered.WhitelistGroups, g => g.IsDefault);
        Assert.True(reloadStore.Save(recovered, userInitiated: false));
        var verifyStore = this.CreateStore();
        var afterHeal = verifyStore.Load();
        Assert.Equal(ConfigurationLoadStatus.LoadedPrimary, verifyStore.LastLoadResult.Status);
        Assert.Single(afterHeal.WhitelistGroups, g => g.IsDefault);
        Assert.Single(afterHeal.ManualOverrides, e => e.ItemId == 1001u && e.IsProtected);
        var restored = Assert.Single(afterHeal.OrganizationRulesByCharacter["char01"]);
        Assert.Empty(restored.WhitelistGroupIds);
        Assert.Equal(WhitelistMatchMode.None, restored.WhitelistMode);
        Assert.Equal(["retA"], restored.AssignedRetainerKeys);
    }

    [Fact]
    public void LegacyV3PreMultiGroupUpgrade_MigratesWhitelistGroupsAndOrgRulesAndArchivesPreMigrationCopy()
    {
        // 模拟已是 v3 版本但尚无 WhitelistGroups / GroupIds / RuleVersion 的老用户配置
        const string legacyV3Json = """
        {
          "Version": 3,
          "RulePolicyVersion": 3,
          "LowDifficultyMaxScore": 2.5,
          "PriorityKeepMinScore": 7.5,
          "NpcGilPurchaseMaxUnitPrice": 1500,
          "ExpensiveNpcGilWeight": 8.0,
          "ManualOverrides": [
            { "ItemId": 44001, "IsProtected": true, "Note": "7.x 爆发药" }
          ],
          "OrganizationRulesByCharacter": {
            "char_v3": [
              {
                "RuleId": "r_v3_old",
                "Name": "全部材料",
                "Enabled": true,
                "AssignedRetainerKeys": ["ret_v3_1"]
              }
            ]
          }
        }
        """;
        File.WriteAllText(this.primaryPath, legacyV3Json, Encoding.UTF8);

        var store = this.CreateStore();
        var migrated = store.Load();
        Assert.Equal(ConfigurationLoadStatus.MigratedPrimary, store.LastLoadResult.Status);
        Assert.NotNull(store.LastLoadResult.PreMigrationBackupPath);
        Assert.True(File.Exists(store.LastLoadResult.PreMigrationBackupPath));

        // 保留 v3 阈值设置、迁移白名单至 default 组、迁移旧分仓规则为 v2 IncludeCraftingMaterials=true
        Assert.Equal(2.5, migrated.LowDifficultyMaxScore);
        Assert.Equal(1500u, migrated.NpcGilPurchaseMaxUnitPrice);
        Assert.Equal([BuiltInWhitelistGroups.DefaultGroupId], Assert.Single(migrated.ManualOverrides).GroupIds);
        var rule = Assert.Single(migrated.OrganizationRulesByCharacter["char_v3"]);
        Assert.Equal(RetainerOrganizationRule.CurrentRuleVersion, rule.RuleVersion);
        Assert.True(rule.IncludeCraftingMaterials);
        Assert.Equal(["ret_v3_1"], rule.AssignedRetainerKeys);

        // 重复加载同一损坏文件时不产生重复归档
        File.WriteAllText(this.primaryPath, "broken-again", Encoding.UTF8);
        var s1 = this.CreateStore();
        s1.Load();
        var s2 = this.CreateStore();
        s2.Load();
        Assert.Single(Directory.GetFiles(this.tempRoot, "StockMate.json.corrupt-*"));
    }

    [Fact]
    public void SaveAndReload_MultiRuleSharedRetainerBindings_SurviveNormalizationAndBackupRecovery()
    {
        var store = this.CreateStore();
        var cfg = new Configuration();
        var org = cfg.CreateOrganizationStore();
        var r1 = org.AddRule("char01", new RetainerOrganizationRule
        {
            Name = "常用材料",
            IncludeCraftingMaterials = true,
            CraftingSubCategoryIds = [48u],
        });
        var r2 = org.AddRule("char01", new RetainerOrganizationRule
        {
            Name = "鱼饵杂货",
            MaterialCategories = [MaterialCategoryGroup.Remaining],
            RemainingSubCategoryIds = [33u],
        });
        Assert.True(org.AssignRetainerToRule("char01", "ret_shared", r1.RuleId));
        Assert.True(org.AssignRetainerToRule("char01", "ret_shared", r2.RuleId));
        Assert.True(org.AssignRetainerToRule("char01", "ret_second", r2.RuleId));
        cfg.ApplyOrganizationRules(org);
        Assert.True(store.Save(cfg, userInitiated: true));

        // 正常重启重载：共享雇员绑定在两条规则中完整保留。
        var reloadStore = this.CreateStore();
        var reloaded = reloadStore.Load();
        var rules = reloaded.OrganizationRulesByCharacter["char01"];
        Assert.Equal(2, rules.Count);
        Assert.Equal(["ret_shared"], rules[0].AssignedRetainerKeys);
        Assert.Equal(["ret_shared", "ret_second"], rules[1].AssignedRetainerKeys);

        // 主文件损坏后从备份恢复：共享雇员绑定同样完整保留。
        File.WriteAllText(this.primaryPath, "{corrupt", Encoding.UTF8);
        var recoverStore = this.CreateStore();
        var recovered = recoverStore.Load();
        var recoveredRules = recovered.OrganizationRulesByCharacter["char01"];
        Assert.Equal(2, recoveredRules.Count);
        Assert.Equal(["ret_shared"], recoveredRules[0].AssignedRetainerKeys);
        Assert.Equal(["ret_shared", "ret_second"], recoveredRules[1].AssignedRetainerKeys);
    }

    private static Configuration BuildSampleConfig(string customGroupName, uint[] itemIds, string ruleName, string retainerKey)
    {
        var cfg = new Configuration();
        var wl = cfg.CreateManualOverrides();
        var group = wl.CreateGroup(customGroupName);
        wl.AddRangeToGroup(itemIds, group.GroupId, $"备注_{customGroupName}");
        cfg.ApplyManualOverrides(wl);

        var org = cfg.CreateOrganizationStore();
        var rule = org.AddRule("char01");
        rule.Name = ruleName;
        rule.IncludeCraftingMaterials = true;
        rule.CraftingSubCategoryIds = [48u, 49u];
        org.AssignRetainerToRule("char01", retainerKey, rule.RuleId);
        cfg.ApplyOrganizationRules(org);
        cfg.Normalize();
        return cfg;
    }

    private static Configuration CloneViaJson(Configuration source)
    {
        var json = JsonConvert.SerializeObject(source);
        var copy = JsonConvert.DeserializeObject<Configuration>(json)!;
        copy.Normalize();
        return copy;
    }
}
