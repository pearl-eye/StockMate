using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using StockMate;
using StockMate.Automation;
using StockMate.Rules;
using Xunit;

namespace StockMate.ConfigRecovery.Tests;

public sealed class ConfigurationBoundaryTests : IDisposable
{
    private readonly string tempRoot;

    public ConfigurationBoundaryTests()
    {
        this.tempRoot = Path.Combine(Path.GetTempPath(), "StockMate-ConfigBoundary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.tempRoot);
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

    [Fact]
    public void T1_AutoProtectionNotificationsUseEffectiveValueAndStayOutOfSavedConfiguration()
    {
        var config = new Configuration { AutoProtectSpecialWeapons = false };
        var saved = Newtonsoft.Json.JsonConvert.SerializeObject(config);
        var observed = new List<bool>();
        void Changed() => observed.Add(config.AutoProtectSpecialWeapons);
        config.AutoProtectionChanged += Changed;
        config.AutoProtectSpecialWeapons = true;
        config.AutoProtectSpecialWeapons = true;
        config.AutoProtectSpecialWeapons = false;
        Assert.Equal(new[] { true, false }, observed);
        Assert.Equal(saved, Newtonsoft.Json.JsonConvert.SerializeObject(config));
        config.AutoProtectionChanged -= Changed;
        config.AutoProtectSpecialWeapons = true;
        Assert.Equal(new[] { true, false }, observed);
    }

    [Fact]
    public void PrimaryMigration_WhenArchiveDirectoryUnavailable_BlocksAutomaticOverwrite()
    {
        var primaryPath = Path.Combine(this.tempRoot, "StockMate.json");
        // 在 configDirectory 路径放一个同名普通文件，令 Directory.CreateDirectory 稳定失败，模拟迁移前归档失败。
        var blockedConfigDir = Path.Combine(this.tempRoot, "blocked-config-dir");
        File.WriteAllText(blockedConfigDir, "not a directory", Encoding.UTF8);

        var legacyJson = """
        {
          "Version": 1,
          "RulePolicyVersion": 1,
          "SaveSequence": 2,
          "ManualOverrides": [
            { "ItemId": 5001, "IsProtected": true, "Note": "旧版保留" }
          ]
        }
        """;
        File.WriteAllText(primaryPath, legacyJson, Encoding.UTF8);

        var store = new ConfigurationStore(primaryPath, blockedConfigDir, retryDelayMs: 0);
        var loaded = store.Load();

        Assert.Equal(ConfigurationLoadStatus.MigratedPrimary, store.LastLoadResult.Status);
        Assert.Null(store.LastLoadResult.PreMigrationBackupPath);
        Assert.True(store.IsAutomaticOverwriteBlocked);

        // 自动保存必须被拦截，原旧版主文件不得被直接覆盖。
        Assert.False(store.Save(loaded, userInitiated: false));
        Assert.Equal(legacyJson, File.ReadAllText(primaryPath, Encoding.UTF8));
    }

    [Fact]
    public void Save_RotatesLegacyPrimaryToSiblingBakEvenWhenCanonicalPayloadMatchesAfterNormalize()
    {
        var primaryPath = Path.Combine(this.tempRoot, "StockMate.json");
        var configDir = Path.Combine(this.tempRoot, "cfg");
        Directory.CreateDirectory(configDir);

        // 旧版 v1 文件经 Normalize 后规范载荷与待保存对象一致，但磁盘原件是待迁移旧版，保存前应轮转至 .bak。
        var legacyJson = """
        {
          "Version": 1,
          "RulePolicyVersion": 1,
          "SaveSequence": 3
        }
        """;
        File.WriteAllText(primaryPath, legacyJson, Encoding.UTF8);

        var store = new ConfigurationStore(primaryPath, configDir, retryDelayMs: 0);
        var loaded = store.Load();
        Assert.Equal(ConfigurationLoadStatus.MigratedPrimary, store.LastLoadResult.Status);
        Assert.False(store.IsAutomaticOverwriteBlocked);

        Assert.True(store.Save(loaded, userInitiated: true));
        Assert.True(File.Exists(store.SiblingBackupPath));
        Assert.Equal(legacyJson, File.ReadAllText(store.SiblingBackupPath, Encoding.UTF8));
    }

    [Fact]
    public void Load_OversizedVersionIntegerTriggersPartialSalvageInsteadOfTotalCorruption()
    {
        var primaryPath = Path.Combine(this.tempRoot, "StockMate.json");
        var configDir = Path.Combine(this.tempRoot, "cfg-overflow");
        Directory.CreateDirectory(configDir);

        // Version 超出 Int32 范围：TryReadIntProperty 不得抛出 OverflowException 导致整份文件判为 Corrupt，
        // 应保留可读的 ManualOverrides 并进入 PartialSalvageProtected 保护模式。
        var oversizedJson = """
        {
          "Version": 99999999999999999999,
          "RulePolicyVersion": 99999999999999999999,
          "ManualOverrides": [
            { "ItemId": 8888, "IsProtected": true, "Note": "抢救条目" }
          ]
        }
        """;
        File.WriteAllText(primaryPath, oversizedJson, Encoding.UTF8);

        var store = new ConfigurationStore(primaryPath, configDir, retryDelayMs: 0);
        var loaded = store.Load();

        Assert.Equal(ConfigurationLoadStatus.PartialSalvageProtected, store.LastLoadResult.Status);
        Assert.True(store.IsAutomaticOverwriteBlocked);
        Assert.Contains(loaded.ManualOverrides, o => o.ItemId == 8888 && o.IsProtected);
    }

    [Fact]
    public void RecipeNoteLayout_ComputePlacementClampsToSmallViewportAndFlipsAroundObstacles()
    {
        var book = new LayoutRect(20, 20, 500, 400);

        // 极小屏幕边界：坐标与宽高必须安全钳制在视口内，不产生 NaN 或负尺寸。
        var tiny = RecipeNoteLayout.ComputePlacement(
            screenW: 200f, screenH: 150f, book, desiredW: 560f, desiredH: 360f, scale: 1f,
            RecipeNoteDockMode.Left, reserveArtisanRight: false);
        Assert.True(float.IsFinite(tiny.X) && float.IsFinite(tiny.Y));
        Assert.True(tiny.X >= 4f && tiny.Y >= 4f);
        Assert.True(tiny.Width <= 192f && tiny.Height <= 142f);

        // Auto 模式：右侧被 Artisan 占位且窗口贴左边界时，能自动切换到下方或摘要条且不越界。
        var autoPlaced = RecipeNoteLayout.ComputePlacement(
            screenW: 1920f, screenH: 1080f, new LayoutRect(100, 100, 520, 420),
            desiredW: 540f, desiredH: 320f, scale: 1f,
            RecipeNoteDockMode.Auto, reserveArtisanRight: true);
        Assert.True(autoPlaced.X >= 4f && autoPlaced.Y >= 4f);
        Assert.True(autoPlaced.X + autoPlaced.Width <= 1916f);
        Assert.True(autoPlaced.Y + autoPlaced.Height <= 1076f);
    }
}
