using System;
using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using StockMate.Automation;

namespace StockMate.NativeUi;

internal sealed partial class RecipeNoteAddon
{
    private FlexLayoutNode BuildSummaryRoot()
    {
        var row = new FlexLayoutNode
        {
            Position = this.ContentStartPosition,
            Width = SummaryContentWidth,
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 8f,
            AutoSize = LayoutAutoSize.Height,
            IsVisible = false,
        };

        using (row.SuspendLayout())
        {
            row.AddNode(new ButtonNode
            {
                String = "展开",
                Size = new Vector2(56f, 24f),
                OnClick = () => this.lifecycle.EnqueueDeferred(() =>
                {
                    this.controller.ExpandedFromSummary = true;
                    this.SyncAll(force: true);
                }),
            });

            this.summaryTextNode = new TextNode
            {
                Role = UITextRole.Body,
                FontSize = 13,
                Size = new Vector2(SummaryContentWidth - 64f, 22f),
            };
            row.AddNode(this.summaryTextNode, LayoutItemOptions.FillWidth);
        }

        return row;
    }

    private FlexLayoutNode BuildPanelRoot()
    {
        var root = new FlexLayoutNode
        {
            Position = this.ContentStartPosition,
            Width = PanelContentWidth,
            Orientation = LayoutOrientation.Vertical,
            CrossAlign = LayoutAlignment.Stretch,
            ItemSpacing = 6f,
            AutoSize = LayoutAutoSize.Height,
        };

        using (root.SuspendLayout())
        {
            root.AddNode(this.BuildHeaderRow());
            root.AddNode(this.BuildControlRow());
            root.AddNode(this.BuildMaterialsTable());

            this.crystalsNode = new TextNode
            {
                Role = UITextRole.Secondary,
                FontSize = 12,
                Size = new Vector2(PanelContentWidth, 18f),
                IsVisible = false,
            };
            this.crystalsNode.AddTextFlags(TextFlags.WordWrap, TextFlags.MultiLine);
            root.AddNode(this.crystalsNode);

            root.AddNode(new SeparatorNode(SeparatorKind.Solid) { Width = PanelContentWidth });
            root.AddNode(this.BuildPrimaryActionRow());
            root.AddNode(this.BuildRestockIdleRow());
            root.AddNode(this.BuildRestockRunningRow());

            this.toastNode = new TextNode
            {
                Role = UITextRole.Accent,
                FontSize = 12,
                Size = new Vector2(PanelContentWidth, 18f),
                IsVisible = false,
            };
            this.toastNode.AddTextFlags(TextFlags.WordWrap, TextFlags.MultiLine);
            root.AddNode(this.toastNode);
        }

        return root;
    }

    private FlexLayoutNode BuildHeaderRow()
    {
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 6f,
            Height = 26f,
        };

        using (row.SuspendLayout())
        {
            this.resultIconNode = new ImageNode
            {
                Size = new Vector2(24f, 24f),
                FitTexture = true,
                ShowClickableCursor = true,
            };
            this.resultIconNode.AddEvent(AtkEventType.MouseClick, () => this.CopyResultName());
            row.AddNode(this.resultIconNode);

            this.resultTitleNode = new TextNode
            {
                Role = UITextRole.Heading,
                FontSize = 14,
                Size = new Vector2(220f, 22f),
                ShowClickableCursor = true,
            };
            this.resultTitleNode.AddEvent(AtkEventType.MouseClick, () => this.CopyResultName());
            row.AddNode(this.resultTitleNode, LayoutItemOptions.FillWidth);

            this.craftableSummaryNode = new TextNode
            {
                Role = UITextRole.Secondary,
                FontSize = 12,
                AlignmentType = AlignmentType.Right,
                Size = new Vector2(186f, 20f),
            };
            row.AddNode(this.craftableSummaryNode);

            this.collapseButton = new ButtonNode
            {
                String = "收起",
                Size = new Vector2(46f, 22f),
                IsVisible = false,
                OnClick = () => this.lifecycle.EnqueueDeferred(() =>
                {
                    this.controller.ExpandedFromSummary = false;
                    this.SyncAll(force: true);
                }),
            };
            row.AddNode(this.collapseButton);
        }

        return row;
    }

    private FlexLayoutNode BuildControlRow()
    {
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 6f,
            Height = 26f,
        };

        using (row.SuspendLayout())
        {
            row.AddNode(new TextNode
            {
                Role = UITextRole.Body,
                FontSize = 12,
                String = "制作次数",
                Size = new Vector2(54f, 20f),
            });

            this.craftCountInput = new NumericInputNode
            {
                Min = 1,
                Max = 999,
                Step = 1,
                Size = new Vector2(100f, 24f),
                OnValueUpdate = val =>
                {
                    if (!this.suppressControlEvents)
                    {
                        this.controller.SetCraftCount(val);
                    }
                },
                OnInputComplete = val =>
                {
                    if (!this.suppressControlEvents)
                    {
                        this.controller.SetCraftCount(val);
                    }
                },
            };
            this.craftCountInput.SetValueSilent(this.controller.CraftCount);
            row.AddNode(this.craftCountInput);

            row.AddNode(new ButtonNode
            {
                String = "+1",
                Size = new Vector2(36f, 24f),
                OnClick = () => this.lifecycle.EnqueueDeferred(() => this.controller.AdjustCraftCount(1)),
            });

            row.AddNode(new ButtonNode
            {
                String = "+10",
                Size = new Vector2(42f, 24f),
                OnClick = () => this.lifecycle.EnqueueDeferred(() => this.controller.AdjustCraftCount(10)),
            });

            this.onlyNeededCheckbox = new CheckboxNode
            {
                String = "仅看背包缺的材料",
                Size = new Vector2(116f, 22f),
                OnClick = isChecked =>
                {
                    if (!this.suppressControlEvents)
                    {
                        this.controller.OnlyNeeded = isChecked;
                    }
                },
            };
            row.AddNode(this.onlyNeededCheckbox);

            row.AddNode(new ResNode { Size = Vector2.Zero }, LayoutItemOptions.FillWidth);

            this.dockDropDown = new DropDownNode<RecipeNoteDockMode>
            {
                Size = new Vector2(114f, 24f),
                MaxListOptions = AllDockModes.Count,
                Options = AllDockModes,
                GetLabelFunction = static mode => RecipeNoteLayout.GetDockModeLabel(mode),
                SelectedOption = this.plugin.Configuration.RecipeNoteDockMode,
                OnOptionSelected = mode => this.lifecycle.EnqueueDeferred(() =>
                {
                    this.controller.SetDockMode(mode);
                    if (mode == RecipeNoteDockMode.Free)
                    {
                        this.Close();
                    }
                    else
                    {
                        this.SyncAll(force: true);
                        this.SyncNow();
                    }
                }),
            };
            row.AddNode(this.dockDropDown);
        }

        return row;
    }

    private FlexLayoutNode BuildMaterialsTable()
    {
        var box = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            CrossAlign = LayoutAlignment.Stretch,
            Padding = LayoutEdges.Symmetric(8f, 6f),
            ItemSpacing = 3f,
            Background = BackgroundType.InsetFrame,
            AutoSize = LayoutAutoSize.Height,
        };

        using (box.SuspendLayout())
        {
            var header = new FlexLayoutNode
            {
                Padding = new LayoutEdges(0f, 0f, 12f, 0f),
                Orientation = LayoutOrientation.Horizontal,
                CrossAlign = LayoutAlignment.Center,
                ItemSpacing = 6f,
                Height = 18f,
            };
            using (header.SuspendLayout())
            {
                header.AddNode(CreateCellText("材料", ColNameWidth, AlignmentType.Left, UITextRole.Secondary), LayoutItemOptions.FillWidth);
                header.AddNode(CreateCellText("需求", ColNeedWidth, AlignmentType.Right, UITextRole.Secondary));
                header.AddNode(CreateCellText("背包", ColBagWidth, AlignmentType.Right, UITextRole.Secondary));
                header.AddNode(CreateCellText("雇员 / 鞍囊", ColOtherWidth, AlignmentType.Right, UITextRole.Secondary));
                header.AddNode(CreateCellText("待提取", ColWithdrawWidth, AlignmentType.Right, UITextRole.Secondary));
                header.AddNode(CreateCellText("缺少", ColShortageWidth, AlignmentType.Right, UITextRole.Secondary));
            }

            box.AddNode(header);
            box.AddNode(new SeparatorNode(SeparatorKind.Dashed));

            this.materialScroll = new ScrollingNode
            {
                Height = 22f,
                ItemSpacing = 3f,
                ScrollSpeed = 25,
                ScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            this.materialScroll.ScrollBarNode.IsAcceptingMouseWheelEvents = true;
            box.AddNode(this.materialScroll);

            this.emptyMaterialsNode = new TextNode
            {
                Role = UITextRole.Secondary,
                FontSize = 12,
                AlignmentType = AlignmentType.Center,
                String = "背包材料已备齐。",
                Size = new Vector2(PanelContentWidth - 20f, 22f),
                IsVisible = false,
            };
            this.materialScroll.AddNode(this.emptyMaterialsNode);
        }

        return box;
    }

    private MaterialRowNodes CreateMaterialRow()
    {
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 6f,
            Height = 22f,
            IsVisible = false,
        };

        var holder = new MaterialRowNodes(row);

        using (row.SuspendLayout())
        {
            var nameBox = new FlexLayoutNode
            {
                Orientation = LayoutOrientation.Horizontal,
                CrossAlign = LayoutAlignment.Center,
                ItemSpacing = 5f,
                Width = ColNameWidth,
                Height = 22f,
            };
            using (nameBox.SuspendLayout())
            {
                holder.Icon = new ImageNode
                {
                    Size = new Vector2(20f, 20f),
                    FitTexture = true,
                    ShowClickableCursor = true,
                };
                holder.Icon.AddEvent(AtkEventType.MouseClick, () => this.CopyMaterialName(holder));
                nameBox.AddNode(holder.Icon);

                holder.Name = new TextNode
                {
                    Role = UITextRole.Body,
                    FontSize = 13,
                    Size = new Vector2(ColNameWidth - 26f, 20f),
                    ShowClickableCursor = true,
                };
                holder.Name.AddTextFlags(TextFlags.Ellipsis);
                holder.Name.AddEvent(AtkEventType.MouseClick, () => this.CopyMaterialName(holder));
                nameBox.AddNode(holder.Name, LayoutItemOptions.FillWidth);
            }

            row.AddNode(nameBox, LayoutItemOptions.FillWidth);

            holder.Need = CreateCellText("0", ColNeedWidth, AlignmentType.Right, UITextRole.Body);
            holder.Bag = CreateCellText("0", ColBagWidth, AlignmentType.Right, UITextRole.Body);
            holder.Other = CreateCellText("0 / 0", ColOtherWidth, AlignmentType.Right, UITextRole.Secondary);
            holder.Withdraw = CreateCellText("0", ColWithdrawWidth, AlignmentType.Right, UITextRole.Secondary);
            holder.Shortage = CreateCellText("0", ColShortageWidth, AlignmentType.Right, UITextRole.Secondary);

            row.AddNode(holder.Need);
            row.AddNode(holder.Bag);
            row.AddNode(holder.Other);
            row.AddNode(holder.Withdraw);
            row.AddNode(holder.Shortage);
        }

        return holder;
    }

    private FlexLayoutNode BuildPrimaryActionRow()
    {
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 8f,
            Height = 26f,
        };

        using (row.SuspendLayout())
        {
            row.AddNode(new ButtonNode
            {
                String = "全部加入白名单",
                Size = new Vector2(114f, 26f),
                OnClick = () => this.lifecycle.EnqueueDeferred(() =>
                {
                    if (this.controller.Summary is { } summary)
                    {
                        this.controller.ProtectMaterials(summary);
                    }
                }),
            });

            this.recursiveCheckbox = new CheckboxNode
            {
                String = "包含各级配方材料",
                Size = new Vector2(116f, 22f),
                OnClick = isChecked =>
                {
                    if (!this.suppressControlEvents)
                    {
                        this.controller.RecursiveProtect = isChecked;
                        this.SyncAll(force: false);
                    }
                },
            };
            row.AddNode(this.recursiveCheckbox);

            row.AddNode(new ResNode { Size = Vector2.Zero }, LayoutItemOptions.FillWidth);

            row.AddNode(new ButtonNode
            {
                String = "打开主窗口",
                Size = new Vector2(108f, 26f),
                OnClick = () => this.lifecycle.EnqueueDeferred(() => this.uiHost.OpenMainWindow()),
            });
        }

        return row;
    }

    private FlexLayoutNode BuildRestockIdleRow()
    {
        var primaryHeight = this.Style.GetButtonSpec(ButtonStyle.ButtonB).DefaultSize.Y;
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 8f,
            Height = primaryHeight,
        };

        using (row.SuspendLayout())
        {
            this.withdrawButton = new ButtonNode
            {
                ButtonStyle = ButtonStyle.ButtonB,
                String = "从雇员提取材料",
                Size = new Vector2(160f, primaryHeight),
                OnClick = () => this.lifecycle.EnqueueDeferred(() =>
                {
                    if (this.controller.Summary is { } summary && this.controller.CanStartWithdraw(summary))
                    {
                        this.controller.StartWithdraw(summary);
                    }
                }),
            };
            row.AddNode(this.withdrawButton);

            row.AddNode(new TextNode
            {
                Role = UITextRole.Secondary,
                FontSize = 12,
                String = "背包请留 1 格。优先取出 NQ，可能整组取出。",
                Size = new Vector2(PanelContentWidth - 168f, 20f),
            }, LayoutItemOptions.FillWidth);
        }

        this.idleRestockRow = row;
        return row;
    }

    private FlexLayoutNode BuildRestockRunningRow()
    {
        var row = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign = LayoutAlignment.Center,
            ItemSpacing = 8f,
            Height = 26f,
            IsVisible = false,
        };

        using (row.SuspendLayout())
        {
            row.AddNode(new ButtonNode
            {
                String = "停止提取材料",
                Size = new Vector2(88f, 26f),
                OnClick = () => this.lifecycle.EnqueueDeferred(this.controller.StopWithdraw),
            });

            this.restockProgressBar = new ProgressBarNode
            {
                Size = new Vector2(PanelContentWidth - 116f, 22f),
            };
            row.AddNode(this.restockProgressBar, LayoutItemOptions.FillWidth);
        }

        this.runningRestockRow = row;
        return row;
    }

    private static TextNode CreateCellText(string text, float width, AlignmentType alignment, UITextRole role) => new()
    {
        Role = role,
        FontSize = 12,
        AlignmentType = alignment,
        String = text,
        Size = new Vector2(width, 20f),
    };
}
