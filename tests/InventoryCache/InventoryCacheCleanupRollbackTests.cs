using StockMate.Inventory;
using Xunit;

namespace StockMate.InventoryCacheTests;

public sealed class InventoryCacheCleanupRollbackTests : IDisposable
{
    private const string BothCharacters = """
        {"Version":2,"Characters":{
            "A":{"Containers":[],"ArmoireCabinetRowIds":[1]},
            "B":{"Containers":[],"ArmoireCabinetRowIds":[2]}
        }}
        """;

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("StockMate-CleanupRollback-");
    private readonly InventoryCacheStore store;

    public InventoryCacheCleanupRollbackTests()
    {
        this.store = new InventoryCacheStore(this.directory.FullName);
    }

    public void Dispose() => this.directory.Delete(recursive: true);

    [Fact]
    public void BackupOnly_ExclusiveLockLeavesPrimaryAbsentAndCanRetryAfterUnlock()
    {
        File.WriteAllText(this.store.BackupPath, BothCharacters);
        var service = this.Open(InventoryCacheLoadOutcome.RecoveredFromBackup);

        using (new FileStream(this.store.BackupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = service.TryDeleteHistoricalCharacter("B");
            Assert.Equal(CacheCleanupFailureReason.PersistenceFailed, result.FailureReason);
            Assert.False(File.Exists(this.store.FilePath));
        }

        Assert.Equal(BothCharacters, File.ReadAllText(this.store.BackupPath));
        this.AssertRetrySucceeds(service);
    }

    [Fact]
    public void SalvagedPrimary_BackupFailurePreservesOnlyReadableCopy()
    {
        var damaged = BothCharacters.Replace("\"Version\":2", "\"Version\":0");
        File.WriteAllText(this.store.FilePath, damaged);
        var service = this.Open(InventoryCacheLoadOutcome.SalvagedCorruptPrimary);
        this.store.BeforeBackupReplaceHook = () => throw new IOException("备份写入失败");

        Assert.False(service.TryDeleteHistoricalCharacter("B").Succeeded);
        Assert.Equal(damaged, File.ReadAllText(this.store.FilePath));
        Assert.False(File.Exists(this.store.BackupPath));

        this.store.BeforeBackupReplaceHook = null;
        this.AssertRetrySucceeds(service);
    }

    [Fact]
    public void HealthyPrimary_PrimaryFailureRestoresPreviousBackupExactly()
    {
        var oldBackup = BothCharacters.Replace("[2]", "[3]");
        File.WriteAllText(this.store.FilePath, BothCharacters);
        File.WriteAllText(this.store.BackupPath, oldBackup);
        var service = this.Open(InventoryCacheLoadOutcome.CleanPrimary);
        this.store.BeforePrimaryReplaceHook = () => throw new IOException("主文件写入失败");

        Assert.False(service.TryDeleteHistoricalCharacter("B").Succeeded);
        Assert.Equal(BothCharacters, File.ReadAllText(this.store.FilePath));
        Assert.Equal(oldBackup, File.ReadAllText(this.store.BackupPath));

        this.store.BeforePrimaryReplaceHook = null;
        this.AssertRetrySucceeds(service);
    }

    private InventoryCacheManagementService Open(InventoryCacheLoadOutcome expected)
    {
        var lifecycle = new InventoryLifecycleCoordinator(this.store, _ => default, DateTime.UtcNow);
        Assert.Equal(expected, this.store.LastLoadOutcome);
        return new InventoryCacheManagementService(lifecycle, this.store);
    }

    private void AssertRetrySucceeds(InventoryCacheManagementService service)
    {
        var restored = new InventoryCacheStore(this.directory.FullName).Load();
        Assert.Contains("B", restored.Characters.Keys);
        Assert.Empty(this.directory.GetFiles("*.tmp"));

        Assert.True(service.TryDeleteHistoricalCharacter("B").Succeeded);
        var cleaned = new InventoryCacheStore(this.directory.FullName).Load();
        Assert.Equal("A", Assert.Single(cleaned.Characters).Key);
        Assert.Equal(File.ReadAllText(this.store.FilePath), File.ReadAllText(this.store.BackupPath));
        Assert.Empty(this.directory.GetFiles("*.tmp"));
    }
}
