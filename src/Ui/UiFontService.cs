using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin.Services;
using StockMate.Presentation;

namespace StockMate.Ui;

/// <summary>
/// 管理 StockMate 的自定义 ImGui 字体与缩放字号，使用 Dalamud 托管字体图集异步重建并双缓冲切换。
/// </summary>
internal sealed class UiFontService : IDisposable
{
    private const int RebuildDebounceMs = 250;

    private readonly Configuration config;
    private readonly IUiBuilder uiBuilder;
    private readonly IPluginLog log;

    private IFontHandle? activeHandle;
    private IFontHandle? pendingHandle;
    private UiFontSettings appliedSettings = new();
    private UiFontSettings scheduledSettings = new();
    private UiFontSettings? pendingSettings;
    private long? rebuildAfterTick;
    private IReadOnlyList<UiFontPreset>? cachedPresets;
    private bool disposed;

    public UiFontService(Configuration config, IUiBuilder uiBuilder, IPluginLog log)
    {
        this.config = config;
        this.uiBuilder = uiBuilder;
        this.log = log;
        this.scheduledSettings = config.UiFont.Normalize();
        if (!this.scheduledSettings.IsDefault)
        {
            this.rebuildAfterTick = 0;
        }
    }

    internal int EffectiveScalePercent => this.appliedSettings.ScalePercent;

    internal bool IsBuilding => this.pendingHandle is not null || this.rebuildAfterTick.HasValue;

    internal string? StatusMessage { get; private set; }

    internal bool HasWarning { get; private set; }

    internal IReadOnlyList<UiFontPreset> GetPresets() =>
        this.cachedPresets ??= UiFontCatalog.DiscoverSystemPresets();

    internal void RefreshPresets() =>
        this.cachedPresets = UiFontCatalog.DiscoverSystemPresets();

    internal void UpdateFrame()
    {
        if (this.disposed)
        {
            return;
        }

        this.PollPendingHandle();

        var desired = this.config.UiFont.Normalize();
        if (desired != this.scheduledSettings)
        {
            this.scheduledSettings = desired;
            this.rebuildAfterTick = Environment.TickCount64 + RebuildDebounceMs;
        }

        if (this.rebuildAfterTick is { } targetTick
            && Environment.TickCount64 >= targetTick
            && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            this.rebuildAfterTick = null;
            this.BeginApplySettings(this.scheduledSettings);
        }
    }

    internal IDisposable? PushFont()
    {
        if (this.disposed)
        {
            return null;
        }

        return this.activeHandle is { Available: true } handle ? handle.Push() : null;
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.pendingHandle?.Dispose();
        this.pendingHandle = null;
        this.activeHandle?.Dispose();
        this.activeHandle = null;
    }

    private void PollPendingHandle()
    {
        if (this.pendingHandle is null)
        {
            return;
        }

        if (this.pendingHandle.LoadException is { } ex)
        {
            this.log.Warning(ex, "[StockMate] 自定义字体构建失败，已保留当前字体。");
            this.StatusMessage = this.activeHandle is not null
                ? $"字体加载失败，已保留当前字体：{ex.Message}"
                : $"字体加载失败，已回退默认字体：{ex.Message}";
            this.HasWarning = true;
            this.pendingHandle.Dispose();
            this.pendingHandle = null;
            this.pendingSettings = null;
            return;
        }

        if (!this.pendingHandle.Available)
        {
            return;
        }

        this.activeHandle?.Dispose();
        this.activeHandle = this.pendingHandle;
        this.pendingHandle = null;
        if (this.pendingSettings is { } next)
        {
            this.appliedSettings = next;
            this.pendingSettings = null;
        }
    }

    private void BeginApplySettings(UiFontSettings settings)
    {
        this.pendingHandle?.Dispose();
        this.pendingHandle = null;
        this.pendingSettings = null;

        if (settings.IsDefault)
        {
            this.activeHandle?.Dispose();
            this.activeHandle = null;
            this.appliedSettings = settings;
            this.StatusMessage = null;
            this.HasWarning = false;
            return;
        }

        var (pathStatus, normalizedPath) = UiFontCatalog.ValidateFontPath(settings.FontPath, File.Exists);
        var useCustomFile = pathStatus == UiFontPathStatus.Valid;
        if (pathStatus == UiFontPathStatus.NotFound)
        {
            this.StatusMessage = "未找到指定的字体文件，已按当前百分比回退默认字体。";
            this.HasWarning = true;
        }
        else if (pathStatus == UiFontPathStatus.UnsupportedExtension)
        {
            this.StatusMessage = "仅支持 .ttf、.otf 或 .ttc 字体文件，已回退默认字体。";
            this.HasWarning = true;
        }
        else
        {
            this.StatusMessage = null;
            this.HasWarning = false;
        }

        var scaleFactor = settings.ScaleFactor;

        var handle = this.uiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            if (useCustomFile)
            {
                var baseSizePx = MathF.Max(10f, this.uiBuilder.DefaultFontSpec.SizePx);
                var targetSizePx = MathF.Max(8f, MathF.Round(baseSizePx * scaleFactor));
                var fontConfig = new SafeFontConfig { SizePx = targetSizePx };
                fontConfig.MergeFont = tk.AddFontFromFile(normalizedPath, fontConfig);
                tk.AddGameSymbol(fontConfig);
                tk.AttachExtraGlyphsForDalamudLanguage(fontConfig);
                tk.AddFontAwesomeIconFont(fontConfig);
                tk.Font = fontConfig.MergeFont;
            }
            else
            {
                tk.AddDalamudDefaultFont(-scaleFactor);
            }
        }));

        this.pendingHandle = handle;
        this.pendingSettings = settings;
    }
}
