using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;

namespace AddonToolkit.Nodes;

/// <summary>通用图块网格选择器节点，支持单选高亮框、图标/文字展示与风格联动。</summary>
public class TileSelectorNode : GridLayoutNode
{
    private readonly List<TileCell> cells = [];
    private          int            selectedIndex;
    private          Vector2?       explicitTileSize;

    /// <summary>构造一个通用图块网格选择器节点。</summary>
    public TileSelectorNode()
    {
        AutoColumns = 4;
        ApplyTileStyle(ResolvedStyle);
    }

    /// <summary>获取或设置当前选中的图块索引。</summary>
    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (cells.Count == 0)
            {
                selectedIndex = 0;
                return;
            }

            var clamped = Math.Clamp(value, 0, cells.Count - 1);
            if (selectedIndex == clamped)
                return;

            selectedIndex = clamped;
            SyncSelectionFrames();
        }
    }

    /// <summary>获取或设置每个图块的固定尺寸；为 null 时使用当前风格的默认图块尺寸。</summary>
    public Vector2? TileSize
    {
        get => explicitTileSize;
        set
        {
            if (explicitTileSize == value)
                return;

            explicitTileSize = value;
            ApplyTileStyle(ResolvedStyle);
        }
    }

    /// <summary>选中图块发生变化时触发的回调。</summary>
    public Action<int>? OnSelectedChanged { get; set; }

    /// <summary>设置图块条目列表并重建网格单元。</summary>
    public void SetItems(IReadOnlyList<TileSelectorItem> items)
    {
        using var scope = SuspendLayout();

        foreach (var cell in cells)
        {
            RemoveNode(cell.Container);
            cell.Container.Dispose();
        }

        cells.Clear();

        var spec     = ResolvedStyle.TileSelector;
        var tileSize = explicitTileSize ?? spec.DefaultTileSize;

        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var item  = items[i];

            var container = new LayerLayoutNode
            {
                Size = tileSize
            };

            var contentLayout = new FlexLayoutNode
            {
                Orientation = LayoutOrientation.Vertical,
                Justify     = LayoutJustify.Center,
                CrossAlign  = LayoutAlignment.Center,
                ItemSpacing = 2.0f
            };

            if (item.Icon is { IsEmpty: false } slice)
            {
                var iconNode = new ImageNode
                {
                    Texture = slice,
                    Size = slice.Size != Vector2.Zero ?
                               Vector2.Min(slice.Size, tileSize - new Vector2(8.0f)) :
                               tileSize - new Vector2(12.0f)
                };
                contentLayout.AddNode(iconNode);
            }
            else if (item.IconID is { } iconID)
            {
                var iconNode = new ImageNode
                {
                    IconID = iconID,
                    Size   = tileSize - new Vector2(12.0f)
                };
                contentLayout.AddNode(iconNode);
            }

            if (item.Label is { IsEmpty: false } labelText)
            {
                var labelNode = new TextNode
                {
                    String = labelText,
                    Role   = UITextRole.Secondary
                };
                contentLayout.AddNode(labelNode);
            }

            container.AddNode
            (
                contentLayout,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Stretch,
                    VerticalAlign   = LayoutAlignment.Stretch
                }
            );

            var frameNode = new ImageNode
            {
                Texture = spec.NormalFrame
            };
            container.AddNode
            (
                frameNode,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Stretch,
                    VerticalAlign   = LayoutAlignment.Stretch
                }
            );

            var hitNode = new CustomComponentNode
            {
                Size       = Vector2.Zero,
                OnSelected = () => SelectTile(index)
            };
            container.AddNode
            (
                hitNode,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Stretch,
                    VerticalAlign   = LayoutAlignment.Stretch
                }
            );

            AddNode(container);
            cells.Add(new TileCell(container, frameNode));
        }

        selectedIndex = cells.Count == 0 ?
                            0 :
                            Math.Clamp(selectedIndex, 0, cells.Count - 1);
        SyncSelectionFrames();
    }

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyTileStyle(style);
    }

    private void SelectTile(int index)
    {
        SelectedIndex = index;
        OnSelectedChanged?.Invoke(index);
    }

    private void ApplyTileStyle(UIStyle style)
    {
        var spec     = style.TileSelector;
        var tileSize = explicitTileSize ?? spec.DefaultTileSize;

        ColumnSpacing = spec.TileGap;
        RowSpacing    = spec.TileGap;

        foreach (var cell in cells)
            cell.Container.Size = tileSize;

        SyncSelectionFrames();
    }

    private void SyncSelectionFrames()
    {
        var spec = ResolvedStyle.TileSelector;

        for (var i = 0; i < cells.Count; i++)
            cells[i].FrameNode.Texture = i == selectedIndex ?
                                             spec.SelectedFrame :
                                             spec.NormalFrame;
    }

    private sealed record TileCell
    (
        LayerLayoutNode Container,
        ImageNode       FrameNode
    );
}
