using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Automation;
using StockMate.Presentation;
using StockMate.Ui;
using ExpandedAtkUnitBase = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase;

namespace StockMate.NativeUi;

/// <summary>
/// 附着在原生传唤铃窗口（RetainerList）旁的纯原生快捷条（AttachedAddon）。
/// 跟随雇员列表的显隐与缩放，使用共用的停靠设置。
/// </summary>
internal sealed class BellQuickBarAddon : AttachedAddon
{
    private const float BaseContentWidth = 168f;
    private const float ContentTopGap = 9f;
    private const float TitleWidth = 86f;
    private const float RowGap = 8f;
    private const float RowPadding = 6f;

    private readonly Plugin plugin;
    private readonly IStockMateUiHost uiHost;
    private readonly NativeUiLifecycleManager lifecycle;

    private bool isActive;
    private ButtonNode? scanButton;
    private ButtonNode? returnButton;
    private ButtonNode? mainButton;
    private Vector2 columnSize;
    private Vector2 rowMinimum;
    private bool lastScanRunning;
    private bool lastScanDisabled;
    private int lastScanProcessed = -1;
    private int lastScanTotal = -1;
    private (Vector2 Position, Vector2 Size, Vector2 Screen, BellQuickBarSettings Settings, bool Moving)? lastFreePlacement;

    [SetsRequiredMembers]
    public BellQuickBarAddon(
        Plugin plugin,
        IStockMateUiHost uiHost,
        NativeUiLifecycleManager lifecycle,
        UIStyle style)
        : base("RetainerList")
    {
        this.plugin = plugin;
        this.uiHost = uiHost;
        this.lifecycle = lifecycle;

        this.InternalName = "StockMateBellBar";
        this.Title = "StockMate";
        this.Style = style;
        this.ShowWindowHeader = true;
        this.OpenMode = AttachedOpenMode.Auto;
        this.ContentPadding = new Vector2(12f, 12f);
        this.Size = new Vector2(200f, 179f);
    }

    protected override bool CanOpen
        => this.isActive
            && this.lifecycle.IsReady
            && this.plugin.Configuration.EnableRetainerListQuickBar
            && this.plugin.Inventory.IsLoggedIn;

    public void SetActive(bool active)
    {
        this.isActive = active;
        if (!active)
        {
            this.Hide();
            this.Close();
        }
        else
        {
            this.Show();
        }
    }

    protected override unsafe AttachmentPlacement ResolvePlacement(AtkUnitBase* host, AtkUnitBase* addon)
    {
        var (origin, extent) = this.ResolveHostAnchorRect(host);
        var list = new LayoutRect(origin.X, origin.Y, extent.X, extent.Y);
        var screen = (Vector2)AtkStage.Instance()->ScreenSize;
        var scale = addon->Scale > 0 ? addon->Scale : 1f;
        var size = this.columnSize * scale;
        var rowWidth = BellQuickBarLayout.RowWidth(extent.X, this.rowMinimum.X * scale, screen.X);
        var row = new Vector2(MathF.Round(rowWidth / scale), this.rowMinimum.Y);
        var free = this.plugin.Configuration.BellQuickBar.Mode == BellQuickBarDockMode.Free;
        if (this.WindowNode is { } window && window.HeaderCollisionNode.IsVisible != free)
            window.HeaderCollisionNode.IsVisible = free;

        // 只接受原生拖动期间和松开时的位移，忽略系统调整窗口位置。
        var moving = free && ((ExpandedAtkUnitBase*)addon)->IsMoving;
        var current = new Vector2(addon->X, addon->Y);
        if (free && this.lastFreePlacement is { } last && (moving || last.Moving)
            && last.Size == size && last.Screen == screen
            && current != last.Position && this.plugin.Configuration.BellQuickBar == last.Settings)
            this.plugin.BellQuickBar.RememberMove(current, size, screen);

        var layout = this.plugin.BellQuickBar.Resolve(list, size, row * scale, screen, 2f);
        var nextSize = layout.Horizontal ? row : this.columnSize;
        if (this.Size != nextSize)
        {
            this.Size = nextSize;
            this.ArrangeButtons(layout.Horizontal);
        }
        var position = layout.Position;
        this.lastFreePlacement = free && size.X > 0 && size.Y > 0 && screen.X > 0 && screen.Y > 0
            ? (Vector2.Round(position), size, screen, this.plugin.Configuration.BellQuickBar, moving) : null;

        // 从右上角换算偏移。共用布局已处理屏幕边界，原生窗口只需应用结果。
        return AttachmentPlacement.RightTop with
        {
            Offset = position - new Vector2(origin.X + extent.X, origin.Y),
            Overflow = AttachmentOverflow.None,
        };
    }

    protected override unsafe void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        this.lastFreePlacement = null;
        // 标准风格标题默认用 Axis 14px 偏平淡，切换为游戏大型窗口标题专用的 TrumpGothic。
        if (this.WindowNode is { } window)
        {
            window.ShowCloseButton = false;
            window.ShowConfigButton = false;
            window.ShowHelpButton = false;
            window.HeaderCollisionNode.IsVisible = this.plugin.Configuration.BellQuickBar.Mode == BellQuickBarDockMode.Free;

            if (window.TitleNode.FontType == FontType.Axis)
            {
                window.TitleNode.FontType = FontType.TrumpGothic;
                window.TitleNode.FontSize = 21;
                window.TitleNode.LineSpacing = 22;
                window.SetTitle(this.Title.ToString());
            }
        }

        var width = this.ComputeContentWidth();
        var primary = this.Style.GetButtonSpec(ButtonStyle.ButtonB).DefaultSize.Y;
        var secondary = this.Style.GetButtonSpec(ButtonStyle.ButtonA).DefaultSize.Y;
        this.scanButton = new ButtonNode
        {
            ButtonStyle = ButtonStyle.ButtonB,
            String = "一键扫描全部雇员",
            Size = new Vector2(width, primary),
            OnClick = () => this.lifecycle.EnqueueDeferred(this.HandleScanClick),
        };
        this.returnButton = new ButtonNode
        {
            ButtonStyle = ButtonStyle.ButtonA,
            String = "预览背包分仓",
            Size = new Vector2(width, secondary),
            OnClick = () => this.lifecycle.EnqueueDeferred(this.uiHost.OpenOrganizationBagReturn),
        };
        this.mainButton = new ButtonNode
        {
            ButtonStyle = ButtonStyle.ButtonA,
            String = "打开主窗口",
            Size = new Vector2(width, secondary),
            OnClick = () => this.lifecycle.EnqueueDeferred(() => this.uiHost.OpenMainWindow()),
        };
        this.scanButton.AttachNode(this);
        this.returnButton.AttachNode(this);
        this.mainButton.AttachNode(this);
        this.SetContentSize(width, ContentTopGap + primary + 8f + secondary * 2 + 6f);
        this.columnSize = this.Size;
        var insets = this.Style.WindowMetrics.ContentInsets;
        this.rowMinimum = new Vector2(this.columnSize.X + 2 * width + TitleWidth + 3 * RowGap,
            MathF.Max(primary, secondary) + insets.Y + insets.W + RowPadding * 2);
        this.ArrangeButtons(false);
        this.SyncState(force: true);
    }

    private void ArrangeButtons(bool horizontal)
    {
        if (this.WindowNode is not { } window || this.scanButton is not { } scan
            || this.returnButton is not { } bag || this.mainButton is not { } main)
            return;

        window.DividingLineNode.IsVisible = !horizontal;
        var start = this.ContentStartPosition;
        if (!horizontal)
        {
            var width = this.ComputeContentWidth();
            scan.Width = bag.Width = main.Width = width;
            scan.Position = start + new Vector2(0, ContentTopGap);
            bag.Position = scan.Position + new Vector2(0, scan.Height + 8f);
            main.Position = bag.Position + new Vector2(0, bag.Height + 6f);
            return;
        }

        // 调整窗口尺寸会重建主题标题栏。横排时把标题移到按钮左边，收起装饰线。
        window.Chrome.UpdateLayout(this.Size, false);
        var top = this.Style.WindowMetrics.ContentInsets.Y + RowPadding;
        var height = MathF.Max(scan.Height, bag.Height);
        window.HeaderContainerNode.Position = new Vector2(start.X, top);
        window.TitleNode.Position = Vector2.Zero;
        window.TitleNode.Size = new Vector2(TitleWidth, height);
        var buttonWidth = MathF.Floor((this.ContentSize.X - TitleWidth - RowGap * 3) / 3);
        var first = start.X + TitleWidth + RowGap;
        var step = buttonWidth + RowGap;
        scan.Width = bag.Width = main.Width = buttonWidth;
        scan.Position = new Vector2(first, top + (height - scan.Height) / 2);
        bag.Position = new Vector2(first + step, top + (height - bag.Height) / 2);
        main.Position = new Vector2(first + step * 2, bag.Position.Y);
    }

    protected override unsafe void OnUpdate(AtkUnitBase* addon)
    {
        if (!this.lifecycle.IsReady)
        {
            return;
        }

        if (!this.CanOpen)
        {
            this.lifecycle.EnqueueDeferred(this.Close);
            return;
        }

        this.SyncState(force: false);
    }

    protected override unsafe void OnFinalize(AtkUnitBase* addon)
    {
        this.lastFreePlacement = null;
        this.scanButton = null;
        this.returnButton = null;
        this.mainButton = null;
        this.lastScanProcessed = -1;
        this.lastScanTotal = -1;
    }

    private float ComputeContentWidth()
    {
        var insets = this.Style.WindowMetrics.ContentInsets;
        var minContentWidth = this.Style.WindowMetrics.MinimumSize.X
            - (insets.X + insets.Z + (this.ContentPadding.X * 2f));
        return MathF.Max(BaseContentWidth, minContentWidth);
    }

    private void SyncState(bool force)
    {
        if (!this.IsAllocated || this.scanButton is null)
        {
            return;
        }

        var scan = this.plugin.RetainerAutoScan;
        var scanRunning = scan.IsRunning;
        var disabled = !scanRunning && this.plugin.IsAnyAutomationRunning;
        var processed = scanRunning ? scan.ProcessedCount : -1;
        var total = scanRunning ? scan.TotalCount : -1;

        if (!force
            && scanRunning == this.lastScanRunning
            && disabled == this.lastScanDisabled
            && processed == this.lastScanProcessed
            && total == this.lastScanTotal)
        {
            return;
        }

        this.lastScanRunning = scanRunning;
        this.lastScanDisabled = disabled;
        this.lastScanProcessed = processed;
        this.lastScanTotal = total;

        this.scanButton.String = scanRunning
            ? (total > 0 ? $"停止扫描 ({processed}/{total})" : "停止扫描")
            : "一键扫描全部雇员";
        this.scanButton.IsEnabled = !disabled;
    }

    private void HandleScanClick()
    {
        var scan = this.plugin.RetainerAutoScan;
        if (scan.IsRunning)
        {
            scan.Stop();
            return;
        }

        if (!scan.TryStartFullScan(out var reason))
        {
            this.plugin.PrintNotice(reason);
        }
    }
}
