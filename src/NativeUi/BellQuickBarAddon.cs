using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Ui;

namespace StockMate.NativeUi;

/// <summary>
/// 附着在原生传唤铃窗口（RetainerList）旁的纯原生快捷条（AttachedAddon）。
/// 顶边与宿主严格平齐，采用游戏原生标题栏与主次按钮层次，自动同步显隐、位置、缩放与层级。
/// </summary>
internal sealed class BellQuickBarAddon : AttachedAddon
{
    private const float BaseContentWidth = 168f;
    private const float ContentTopGap = 9f;

    private readonly Plugin plugin;
    private readonly IStockMateUiHost uiHost;
    private readonly NativeUiLifecycleManager lifecycle;

    private bool isActive;
    private ButtonNode? scanButton;
    private bool lastScanRunning;
    private bool lastScanDisabled;
    private int lastScanProcessed = -1;
    private int lastScanTotal = -1;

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
        this.Placement = AttachmentPlacement.RightTop with
        {
            Gap = 2f,
            Offset = Vector2.Zero,
            Overflow = AttachmentOverflow.FlipAndClamp,
        };
        this.Size = new Vector2(200f, 179f);
    }

    protected override bool CanOpen
        => this.isActive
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

    protected override unsafe void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        // 附着在传唤铃旁的侧边栏不显示关闭按钮，也禁止用户误拖动脱离宿主对齐位置；
        // 标准风格标题默认用 Axis 14px 偏平淡，切换为游戏大型窗口标题专用的 TrumpGothic。
        if (this.WindowNode is { } window)
        {
            window.ShowCloseButton = false;
            window.ShowConfigButton = false;
            window.ShowHelpButton = false;
            window.HeaderCollisionNode.IsVisible = false;

            if (window.TitleNode.FontType == FontType.Axis)
            {
                window.TitleNode.FontType = FontType.TrumpGothic;
                window.TitleNode.FontSize = 21;
                window.TitleNode.LineSpacing = 22;
                window.SetTitle(this.Title.ToString());
            }
        }

        var contentWidth = this.ComputeContentWidth();
        var primaryHeight = this.Style.GetButtonSpec(ButtonStyle.ButtonB).DefaultSize.Y;
        var secondaryHeight = this.Style.GetButtonSpec(ButtonStyle.ButtonA).DefaultSize.Y;

        var root = new FlexLayoutNode
        {
            Position = this.ContentStartPosition + new Vector2(0f, ContentTopGap),
            Width = contentWidth,
            Orientation = LayoutOrientation.Vertical,
            CrossAlign = LayoutAlignment.Stretch,
            ItemSpacing = 6f,
            AutoSize = LayoutAutoSize.Height,
        };

        using (root.SuspendLayout())
        {
            this.scanButton = new ButtonNode
            {
                ButtonStyle = ButtonStyle.ButtonB,
                String = "一键扫描全部雇员",
                Size = new Vector2(contentWidth, primaryHeight),
                OnClick = () => this.lifecycle.EnqueueDeferred(this.HandleScanClick),
            };
            root.AddNode(this.scanButton, new LayoutItemOptions
            {
                Margin = LayoutEdges.FromBottom(2f),
            });

            root.AddNode(new ButtonNode
            {
                ButtonStyle = ButtonStyle.ButtonA,
                String = "背包一键归位",
                Size = new Vector2(contentWidth, secondaryHeight),
                OnClick = () => this.lifecycle.EnqueueDeferred(this.uiHost.OpenOrganizationBagReturn),
            });

            root.AddNode(new ButtonNode
            {
                ButtonStyle = ButtonStyle.ButtonA,
                String = "打开主窗口",
                Size = new Vector2(contentWidth, secondaryHeight),
                OnClick = () => this.lifecycle.EnqueueDeferred(() => this.uiHost.OpenMainWindow()),
            });
        }

        root.AttachNode(this);
        root.RecalculateLayout();
        var expectedBodyHeight = primaryHeight + 8f + (secondaryHeight * 2f) + 6f;
        this.SetContentSize(new Vector2(contentWidth, MathF.Max(root.Height, expectedBodyHeight) + ContentTopGap));
        this.SyncState(force: true);
    }

    protected override unsafe void OnUpdate(AtkUnitBase* addon)
    {
        if (!this.CanOpen)
        {
            this.lifecycle.EnqueueDeferred(this.Close);
            return;
        }

        this.SyncState(force: false);
    }

    protected override unsafe void OnFinalize(AtkUnitBase* addon)
    {
        this.scanButton = null;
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
