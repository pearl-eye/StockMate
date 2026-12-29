using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Automation;
using StockMate.Ui;

namespace StockMate.NativeUi;

/// <summary>
/// 附着在游戏原生制作笔记（RecipeNote）旁的纯原生备料面板（AttachedAddon）。
/// 与 ImGui 备料窗共享同一份 <see cref="RecipeNoteRestockController"/>，
/// 支持自动贴边（自动避让 Artisan）、左/右/上/下、仅摘要条展开/收起、原生道具悬浮卡与左键复制全称。
/// </summary>
internal sealed partial class RecipeNoteAddon : AttachedAddon
{
    private const float PanelContentWidth = 556f;
    private const float SummaryContentWidth = 446f;
    private const float ColNameWidth = 212f;
    private const float ColNeedWidth = 48f;
    private const float ColBagWidth = 48f;
    private const float ColOtherWidth = 104f;
    private const float ColWithdrawWidth = 48f;
    private const float ColShortageWidth = 48f;
    private const uint ShortageColorId = 518;

    private static readonly List<RecipeNoteDockMode> AllDockModes = [.. Enum.GetValues<RecipeNoteDockMode>()];

    private readonly Plugin plugin;
    private readonly IStockMateUiHost uiHost;
    private readonly RecipeNoteRestockController controller;
    private readonly NativeUiLifecycleManager lifecycle;
    private readonly Action<string> copyToClipboard;
    private readonly List<MaterialRowNodes> materialRows = [];

    private bool isActive;
    private bool suppressControlEvents;
    private bool isCompactSummaryActive;
    private long lastSyncedStateVersion = -1;
    private int lastVisibleMaterialCount = -1;
    private bool lastRestockRunning;
    private float lastRestockProgress = -1f;
    private string lastRestockStep = string.Empty;
    private string lastToast = string.Empty;
    private string lastResultName = string.Empty;

    private FlexLayoutNode? summaryRoot;
    private TextNode? summaryTextNode;

    private FlexLayoutNode? panelRoot;
    private ImageNode? resultIconNode;
    private TextNode? resultTitleNode;
    private TextNode? craftableSummaryNode;
    private ButtonNode? collapseButton;
    private NumericInputNode? craftCountInput;
    private CheckboxNode? onlyNeededCheckbox;
    private DropDownNode<RecipeNoteDockMode>? dockDropDown;
    private ScrollingNode? materialScroll;
    private TextNode? emptyMaterialsNode;
    private TextNode? crystalsNode;
    private CheckboxNode? recursiveCheckbox;
    private FlexLayoutNode? idleRestockRow;
    private ButtonNode? withdrawButton;
    private FlexLayoutNode? runningRestockRow;
    private ProgressBarNode? restockProgressBar;
    private TextNode? toastNode;

    [SetsRequiredMembers]
    public RecipeNoteAddon(
        Plugin plugin,
        IStockMateUiHost uiHost,
        RecipeNoteRestockController controller,
        NativeUiLifecycleManager lifecycle,
        UIStyle style,
        Action<string> copyToClipboard)
        : base("RecipeNote")
    {
        this.plugin = plugin;
        this.uiHost = uiHost;
        this.controller = controller;
        this.lifecycle = lifecycle;
        this.copyToClipboard = copyToClipboard;

        this.InternalName = "StockMateRecipeNote";
        this.Title = "StockMate 备料";
        this.Style = style;
        this.ShowWindowHeader = false;
        this.OpenMode = AttachedOpenMode.Auto;
        this.ContentPadding = new Vector2(10f, 10f);
        this.Placement = AttachmentPlacement.RightTop with
        {
            Gap = 2f,
            Offset = Vector2.Zero,
            Overflow = AttachmentOverflow.FlipAndClamp,
        };
        this.Size = new Vector2(PanelContentWidth + 28f, 320f);
    }

    protected override bool CanOpen
        => this.isActive
            && this.lifecycle.IsReady
            && this.plugin.Configuration.EnableRecipeNotePanel
            && this.plugin.Configuration.RecipeNoteDockMode != RecipeNoteDockMode.Free
            && this.plugin.Inventory.IsLoggedIn
            && this.controller.HasSelectedRecipeReady();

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
        var mode = this.plugin.Configuration.RecipeNoteDockMode;
        var side = mode switch
        {
            RecipeNoteDockMode.Left => AttachSide.Left,
            RecipeNoteDockMode.Right => AttachSide.Right,
            RecipeNoteDockMode.Below => AttachSide.Bottom,
            RecipeNoteDockMode.Above => AttachSide.Top,
            _ => this.controller.IsArtisanLoaded(Environment.TickCount64) ? AttachSide.Left : AttachSide.Right,
        };

        return new AttachmentPlacement
        {
            Side = side,
            Alignment = AttachAlignment.Start,
            Gap = 2f,
            Offset = Vector2.Zero,
            ViewportPadding = 8f,
            Overflow = AttachmentOverflow.FlipAndClamp,
        };
    }

    protected override unsafe void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        this.materialRows.Clear();
        this.lastSyncedStateVersion = -1;
        this.lastVisibleMaterialCount = -1;
        this.lastToast = string.Empty;
        this.lastResultName = string.Empty;

        this.summaryRoot = this.BuildSummaryRoot();
        this.summaryRoot.AttachNode(this);

        this.panelRoot = this.BuildPanelRoot();
        this.panelRoot.AttachNode(this);

        this.SyncAll(force: true);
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

        this.SyncAll(force: false);
    }

    protected override unsafe void OnFinalize(AtkUnitBase* addon)
    {
        this.materialRows.Clear();
        this.summaryRoot = null;
        this.summaryTextNode = null;
        this.panelRoot = null;
        this.resultIconNode = null;
        this.resultTitleNode = null;
        this.craftableSummaryNode = null;
        this.collapseButton = null;
        this.craftCountInput = null;
        this.onlyNeededCheckbox = null;
        this.dockDropDown = null;
        this.materialScroll = null;
        this.emptyMaterialsNode = null;
        this.crystalsNode = null;
        this.recursiveCheckbox = null;
        this.idleRestockRow = null;
        this.withdrawButton = null;
        this.runningRestockRow = null;
        this.restockProgressBar = null;
        this.toastNode = null;
    }

    private void SyncAll(bool force)
    {
        var now = Environment.TickCount64;
        if (!this.controller.TrySyncSelectedRecipe(now, out var data))
        {
            return;
        }

        var isCompact = this.plugin.Configuration.RecipeNoteDockMode == RecipeNoteDockMode.SummaryOnly
            && !this.controller.ExpandedFromSummary;
        var modeChanged = this.isCompactSummaryActive != isCompact;
        var needsContentSync = force
            || this.lastSyncedStateVersion != this.controller.StateVersion
            || modeChanged;

        if (isCompact)
        {
            if (!needsContentSync)
            {
                return;
            }

            this.isCompactSummaryActive = true;
            if (this.summaryRoot is not null)
            {
                this.summaryRoot.IsVisible = true;
            }

            if (this.panelRoot is not null)
            {
                this.panelRoot.IsVisible = false;
            }

            if (this.summaryTextNode is not null)
            {
                var summaryLabel = $"制作 {data.CraftCount} 次 · 背包可制作 {data.DirectCraftableFromBag} 次 · 待提取 {data.NeedWithdrawKinds} 种 · 缺少 {data.ShortageKinds} 种";
                this.summaryTextNode.String = summaryLabel;
                this.summaryTextNode.TextTooltip = summaryLabel;
            }

            this.lastSyncedStateVersion = this.controller.StateVersion;
            if ((force || modeChanged) && this.summaryRoot is not null)
            {
                this.summaryRoot.RecalculateLayout();
                // ShowWindowHeader=false 时 ContentStartPosition.Y 已含 1×ContentPadding.Y，SetContentSize 仅补 1×，故补足对称底边距。
                this.SetContentSize(new Vector2(SummaryContentWidth, MathF.Max(26f, this.summaryRoot.Height) + this.ContentPadding.Y));
            }

            return;
        }

        var restock = this.plugin.RecipeRestock;
        var restockRunning = restock.IsRunning || restock.IsOpeningBell;
        var restockProgress = restock.Progress;
        var restockStep = restock.IsOpeningBell ? "正在使用传唤铃" : restock.CurrentStepDescription;
        var toast = this.controller.ActiveToastMessage;

        var needsRestockSync = force
            || modeChanged
            || restockRunning != this.lastRestockRunning
            || MathF.Abs(restockProgress - this.lastRestockProgress) > 0.005f
            || !string.Equals(restockStep, this.lastRestockStep, StringComparison.Ordinal);
        var needsToastSync = force
            || modeChanged
            || !string.Equals(toast, this.lastToast, StringComparison.Ordinal);

        if (!needsContentSync && !needsRestockSync && !needsToastSync)
        {
            return;
        }

        var needsResize = force || modeChanged;
        this.isCompactSummaryActive = false;

        if (this.summaryRoot is not null)
        {
            this.summaryRoot.IsVisible = false;
        }

        if (this.panelRoot is not null)
        {
            this.panelRoot.IsVisible = true;
        }

        if (needsContentSync)
        {
            this.lastSyncedStateVersion = this.controller.StateVersion;
            this.lastResultName = data.ResultName;

            if (this.resultIconNode is not null)
            {
                this.resultIconNode.IconID = this.controller.ResultIconId;
                this.resultIconNode.ItemTooltip = data.ResultItemId;
            }

            if (this.resultTitleNode is not null)
            {
                this.resultTitleNode.String = $"{data.ResultName} ×{data.YieldPerCraft * data.CraftCount}";
                this.resultTitleNode.TextTooltip = $"{data.ResultName}\n左键点击可复制名称";
            }

            if (this.craftableSummaryNode is not null)
            {
                this.craftableSummaryNode.String = $"可制作：背包 {data.DirectCraftableFromBag} 次 / 全库存 {data.TotalCraftableWithAllStock} 次";
            }

            if (this.collapseButton is not null)
            {
                this.collapseButton.IsVisible = this.controller.ExpandedFromSummary;
            }

            this.suppressControlEvents = true;
            try
            {
                if (this.craftCountInput is not null && this.craftCountInput.Value != this.controller.CraftCount)
                {
                    this.craftCountInput.SetValueSilent(this.controller.CraftCount);
                }

                if (this.onlyNeededCheckbox is not null && this.onlyNeededCheckbox.IsChecked != this.controller.OnlyNeeded)
                {
                    this.onlyNeededCheckbox.IsChecked = this.controller.OnlyNeeded;
                }

                if (this.recursiveCheckbox is not null && this.recursiveCheckbox.IsChecked != this.controller.RecursiveProtect)
                {
                    this.recursiveCheckbox.IsChecked = this.controller.RecursiveProtect;
                }

                if (this.dockDropDown is not null && this.dockDropDown.SelectedOption != this.plugin.Configuration.RecipeNoteDockMode)
                {
                    this.dockDropDown.SelectedOption = this.plugin.Configuration.RecipeNoteDockMode;
                }
            }
            finally
            {
                this.suppressControlEvents = false;
            }

            var visibleMaterials = this.controller.GetVisibleMaterials(data);
            if (visibleMaterials.Count != this.lastVisibleMaterialCount)
            {
                this.ResizeMaterialList(visibleMaterials.Count);
                this.lastVisibleMaterialCount = visibleMaterials.Count;
                needsResize = true;
            }

            for (var i = 0; i < this.materialRows.Count; i++)
            {
                var rowNodes = this.materialRows[i];
                if (i < visibleMaterials.Count)
                {
                    var line = visibleMaterials[i];
                    rowNodes.BoundDisplayName = line.DisplayName;
                    rowNodes.Icon.IconID = line.IconId;
                    rowNodes.Icon.ItemTooltip = line.ItemId;
                    rowNodes.Name.String = RecipeNoteRestockController.FormatMaterialName(line);
                    rowNodes.Name.Role = line.Depth > 0 ? UITextRole.Secondary : UITextRole.Body;
                    var tooltip = RecipeNoteRestockController.FormatMaterialTooltip(line, data.CraftCount, includeCopyHint: true);
                    rowNodes.Name.TextTooltip = tooltip;
                    rowNodes.Need.String = line.RequiredTotal.ToString();
                    rowNodes.Bag.String = line.BagQuantity.ToString();
                    rowNodes.Other.String = $"{line.RetainerQuantity} / {line.SaddleBagQuantity}";
                    rowNodes.Other.TextTooltip = tooltip;
                    rowNodes.Withdraw.String = line.ToWithdrawFromRetainers.ToString();
                    rowNodes.Withdraw.Role = line.ToWithdrawFromRetainers > 0 ? UITextRole.Accent : UITextRole.Secondary;
                    rowNodes.Shortage.String = line.Shortage.ToString();
                    if (line.Shortage > 0)
                    {
                        rowNodes.Shortage.TextColorID = ShortageColorId;
                    }
                    else
                    {
                        rowNodes.Shortage.Role = UITextRole.Secondary;
                        rowNodes.Shortage.TextColorID = this.Style.GetTextStyle(UITextRole.Secondary).TextColorID;
                    }
                }
                else
                {
                    rowNodes.BoundDisplayName = string.Empty;
                }
            }

            if (this.crystalsNode is not null)
            {
                var crystalText = RecipeNoteRestockController.FormatCrystalsInline(data);
                var showCrystals = crystalText.Length > 0;
                if (this.crystalsNode.IsVisible != showCrystals)
                {
                    needsResize = true;
                }

                this.crystalsNode.IsVisible = showCrystals;
                if (showCrystals)
                {
                    this.crystalsNode.String = crystalText;
                }
            }

            if (this.withdrawButton is not null)
            {
                this.withdrawButton.IsEnabled = this.controller.CanStartWithdraw(data);
            }
        }

        if (needsRestockSync)
        {
            this.lastRestockRunning = restockRunning;
            this.lastRestockProgress = restockProgress;
            this.lastRestockStep = restockStep;

            if (this.idleRestockRow is not null)
            {
                this.idleRestockRow.IsVisible = !restockRunning;
            }

            if (this.runningRestockRow is not null)
            {
                this.runningRestockRow.IsVisible = restockRunning;
            }

            if (restockRunning && this.restockProgressBar is not null)
            {
                this.restockProgressBar.Progress = restockProgress;
                this.restockProgressBar.Text = restockStep;
            }
        }

        if (needsToastSync && this.toastNode is not null)
        {
            var wasVisible = this.toastNode.IsVisible;
            var showToast = toast.Length > 0;
            this.lastToast = toast;
            this.toastNode.IsVisible = showToast;
            if (showToast)
            {
                this.toastNode.String = toast;
            }

            if (wasVisible != showToast)
            {
                needsResize = true;
            }
        }

        if (needsResize && this.panelRoot is not null)
        {
            this.panelRoot.RecalculateLayout();
            this.SetContentSize(new Vector2(PanelContentWidth, MathF.Max(140f, this.panelRoot.Height) + this.ContentPadding.Y));
        }
    }

    private unsafe void ResizeMaterialList(int count)
    {
        if (this.materialScroll is not { } scroll || this.emptyMaterialsNode is null)
            return;

        using (scroll.SuspendLayout())
        {
            scroll.Height = count == 0 ? 22f : MathF.Min(count * 25f + 4f, 248f);
            this.emptyMaterialsNode.IsVisible = count == 0;
            while (this.materialRows.Count < count)
            {
                var row = this.CreateMaterialRow();
                this.materialRows.Add(row);
                scroll.AddNode(row.Row);
                row.Icon.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
                row.Name.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
                row.Other.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            }

            for (var i = 0; i < this.materialRows.Count; i++)
                this.materialRows[i].Row.IsVisible = i < count;
        }

        scroll.RecalculateLayout();
        scroll.ScrollToStart();
    }

    private void CopyResultName()
    {
        if (string.IsNullOrWhiteSpace(this.lastResultName))
        {
            return;
        }

        var name = this.lastResultName;
        this.lifecycle.EnqueueDeferred(() =>
        {
            this.copyToClipboard(name);
            this.controller.Notify($"已复制：{name}", 1800);
        });
    }

    private void CopyMaterialName(MaterialRowNodes holder)
    {
        var name = holder.BoundDisplayName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        this.lifecycle.EnqueueDeferred(() =>
        {
            this.copyToClipboard(name);
            this.controller.Notify($"已复制：{name}", 1800);
        });
    }

    private sealed class MaterialRowNodes(FlexLayoutNode row)
    {
        public FlexLayoutNode Row { get; } = row;
        public ImageNode Icon { get; set; } = null!;
        public TextNode Name { get; set; } = null!;
        public TextNode Need { get; set; } = null!;
        public TextNode Bag { get; set; } = null!;
        public TextNode Other { get; set; } = null!;
        public TextNode Withdraw { get; set; } = null!;
        public TextNode Shortage { get; set; } = null!;
        public string BoundDisplayName { get; set; } = string.Empty;
    }
}
