using System.Text.Json;
using AddonToolkit.Internal.Classes;

namespace AddonToolkit.Classes;

/// <summary>
///     统一读写全部自定义原生界面位置与缩放配置的数据模型。
/// </summary>
internal sealed class AddonConfigFile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true
    };

    private readonly Lock    saveSyncRoot = new();
    private          string? pendingSaveJSON;
    private          Task?   activeSaveTask;

    public Dictionary<string, AddonConfig> AddonConfigs = [];

    public AddonConfig GetAddonConfig
    (
        string addonName
    )
    {
        if (AddonConfigs.TryGetValue(addonName, out var addonConfig))
            return addonConfig;

        var newAddonConfig = new AddonConfig();
        AddonConfigs.Add(addonName, newAddonConfig);
        return newAddonConfig;
    }

    public void ScheduleSave()
    {
        if (!DalamudServices.IsInitialized)
            return;

        string jsonSnapshot;

        try
        {
            jsonSnapshot = JsonSerializer.Serialize(this, SerializerOptions);
        }
        catch (Exception e)
        {
            DLog.Error("序列化 AddonConfig 失败。", e);
            return;
        }

        lock (saveSyncRoot)
        {
            pendingSaveJSON = jsonSnapshot;

            if (activeSaveTask is null ||
                activeSaveTask.IsCompleted)
                activeSaveTask = Task.Run(DrainPendingSavesAsync);
        }
    }

    public async Task SaveAsync()
    {
        ScheduleSave();
        await FlushSaveAsync().ConfigureAwait(false);
    }

    public Task FlushSaveAsync()
    {
        Task? currentTask;

        lock (saveSyncRoot)
            currentTask = activeSaveTask;

        return currentTask ?? Task.CompletedTask;
    }

    public static async Task<AddonConfigFile> LoadAsync()
    {
        var environment = DalamudServices.RequireEnvironment();
        var filePath    = GetConfigFilePath(environment.ConfigDirectory.FullName);

        if (!File.Exists(filePath))
        {
            var newAddonConfig = new AddonConfigFile();
            await newAddonConfig.SaveAsync().ConfigureAwait(false);
            return newAddonConfig;
        }

        AddonConfigFile? addonConfig;

        try
        {
            var data = await environment.ReadAllTextAsync(filePath).ConfigureAwait(false);
            addonConfig = JsonSerializer.Deserialize<AddonConfigFile>(data, SerializerOptions);

            if (addonConfig is null)
            {
                addonConfig = new AddonConfigFile();
                await addonConfig.SaveAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            DLog.Error("反序列化 AddonConfig 失败，创建了新的配置。", e);

            addonConfig = new AddonConfigFile();
            await addonConfig.SaveAsync().ConfigureAwait(false);
        }

        return addonConfig;
    }

    public async Task TryMigrateOldConfigs()
    {
        var environment     = DalamudServices.RequireEnvironment();
        var configDirectory = environment.ConfigDirectory;
        var anyMigrated     = false;

        foreach (var file in configDirectory.EnumerateFiles())
        {
            if (!file.Name.EndsWith(LEGACY_CONFIG_SUFFIX, StringComparison.OrdinalIgnoreCase))
                continue;

            var addonName = file.Name[..^LEGACY_CONFIG_SUFFIX.Length];
            if (string.IsNullOrWhiteSpace(addonName))
                continue;

            try
            {
                var fileData    = await environment.ReadAllTextAsync(file.FullName).ConfigureAwait(false);
                var addonConfig = JsonSerializer.Deserialize<AddonConfig>(fileData, SerializerOptions);

                if (addonConfig is null) continue;

                if (AddonConfigs.TryAdd(addonName, addonConfig))
                {
                    file.Delete();
                    anyMigrated = true;
                }
                else
                    DLog.Debug($"文件“{file.Name}”已存在对应配置，跳过迁移。");
            }
            catch (Exception)
            {
                DLog.Warning($"迁移文件“{file.Name}”失败，创建了新的 AddonConfig。");

                if (AddonConfigs.TryAdd(addonName, new AddonConfig()))
                    anyMigrated = true;
            }
        }

        if (anyMigrated)
            await SaveAsync().ConfigureAwait(false);
    }

    private async Task DrainPendingSavesAsync()
    {
        while (true)
        {
            string? snapshot;

            lock (saveSyncRoot)
            {
                snapshot        = pendingSaveJSON;
                pendingSaveJSON = null;

                if (snapshot is null)
                    return;
            }

            try
            {
                var environment = DalamudServices.Environment;
                if (environment is null)
                    return;

                var filePath = GetConfigFilePath(environment.ConfigDirectory.FullName);
                await environment.WriteAllTextAsync(filePath, snapshot).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                DLog.Error("保存 AddonConfig 文件失败。", e);
            }
        }
    }

    private static string GetConfigFilePath
    (
        string configDirectory
    ) =>
        Path.Combine(configDirectory, CONFIG_FILE_NAME);

    #region 常量

    private const string CONFIG_FILE_NAME     = "addonconfig.json";
    private const string LEGACY_CONFIG_SUFFIX = ".addon.json";

    #endregion
}
