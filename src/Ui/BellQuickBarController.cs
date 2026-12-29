using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using StockMate.Automation;
using StockMate.Presentation;

namespace StockMate.Ui;

/// <summary>两个界面共用定位结果。窗口列表只在绘制时读取，原生回调只使用矩形快照。</summary>
internal sealed class BellQuickBarController(Configuration config, IGameGui gameGui, Action saveConfiguration)
{
    private const int SampleIntervalMs = 125;
    private const int SaveDelayMs = 200;
    private readonly List<LayoutRect> visible = [];
    private LayoutRect[] obstacles = [];
    private long nextSample;
    private long? saveAfter;
    private bool disposed;
    private (LayoutRect Host, Vector2 Column, Vector2 Row, Vector2 Screen, float Gap, BellQuickBarSettings? Settings, LayoutRect[]? Obstacles) last;
    private BellQuickBarPlacement placement;

    internal bool HasPendingSave => this.saveAfter.HasValue;

    internal void ClearPendingSave() => this.saveAfter = null;

    internal void Dispose()
    {
        this.disposed = true;
        this.saveAfter = null;
        this.visible.Clear();
        this.obstacles = [];
    }

    internal void UpdateFrame()
    {
        if (this.disposed)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now >= this.saveAfter && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            this.saveAfter = null;
            saveConfiguration();
        }

        var settings = config.BellQuickBar;
        if (!config.EnableRetainerListQuickBar || gameGui.GameUiHidden || now < this.nextSample
            || (settings.Mode != BellQuickBarDockMode.Auto &&
                (settings.Mode != BellQuickBarDockMode.Free || BellQuickBarLayout.HasPosition(settings.Position))))
            return;

        this.nextSample = now + SampleIntervalMs;
        var host = gameGui.GetAddonByName("RetainerList");
        if (host.IsNull || !host.IsVisible)
        {
            this.obstacles = [];
            return;
        }

        var screen = ImGui.GetIO().DisplaySize;
        this.visible.Clear();
        // 普通 ImGui 窗口可以覆盖快捷栏，不参与停靠位置计算。
        this.ReadNativeWindows(host.Address, screen);
        if (!CollectionsMarshal.AsSpan(this.visible).SequenceEqual(this.obstacles))
            this.obstacles = this.visible.ToArray();
    }

    internal BellQuickBarPlacement Resolve(LayoutRect host, Vector2 column, Vector2 row, Vector2 screen, float gap)
    {
        var settings = config.BellQuickBar;
        var key = (host, column, row, screen, gap, settings, this.obstacles);
        if (key != this.last)
        {
            this.placement = BellQuickBarLayout.Resolve(host, column, row, screen, settings.Mode,
                settings.Position, this.obstacles, gap);
            this.last = key;
        }
        return this.placement;
    }

    internal void RememberMove(Vector2 point, Vector2 size, Vector2 screen)
    {
        if (this.disposed)
        {
            return;
        }

        var next = config.BellQuickBar.Moved(point, size, screen);
        if (next == config.BellQuickBar)
            return;
        config.BellQuickBar = next;
        this.saveAfter = Environment.TickCount64 + SaveDelayMs;
    }

    private unsafe void ReadNativeWindows(nint host, Vector2 screen)
    {
        // DR 的雇员管理面板也可能没有标准窗口边框。
        var dr = gameGui.GetAddonByName("DRAutoRetainerWork");
        if (!dr.IsNull && dr.IsVisible)
            this.Add(new(dr.X, dr.Y, dr.ScaledWidth, dr.ScaledHeight), screen);

        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
            return;
        ref var loaded = ref manager->AllLoadedUnitsList;
        var entries = loaded.Entries;
        var count = Math.Min((int)loaded.Count, entries.Length);
        for (var i = 0; i < count; i++)
        {
            var unit = entries[i].Value;
            if (unit == null || (nint)unit == host || (nint)unit == dr.Address
                || !unit->IsReady || !unit->IsVisible || unit->RootNode == null || unit->WindowNode == null
                || unit->Name.StartsWith("StockMateBellBar\0"u8))
                continue;
            this.Add(new(unit->X, unit->Y, unit->GetScaledWidth(true), unit->GetScaledHeight(true)), screen);
        }
    }

    private void Add(LayoutRect rect, Vector2 screen)
    {
        if (BellQuickBarLayout.IsObstacle(rect, screen))
            this.visible.Add(rect);
    }
}
