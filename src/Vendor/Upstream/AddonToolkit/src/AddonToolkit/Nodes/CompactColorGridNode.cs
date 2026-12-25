using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;

namespace AddonToolkit.Nodes;

/// <summary>紧凑调色板网格节点，适用于多行小色块单选并随 <see cref="UIStyle" /> 切换选框样式。</summary>
public class CompactColorGridNode : GridLayoutNode
{
    private readonly List<ColorCell> cells = [];
    private          int             selectedIndex;

    /// <summary>构造一个紧凑调色板网格节点。</summary>
    public CompactColorGridNode()
    {
        AutoColumns = 8;
        ApplyGridStyle(ResolvedStyle);
    }

    /// <summary>获取或设置当前选中的色块索引。</summary>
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

    /// <summary>选中色块发生变化时触发的回调。</summary>
    public Action<int>? OnSelectedChanged { get; set; }

    /// <summary>设置调色板颜色列表并重建网格色块。</summary>
    public void SetColors(IReadOnlyList<Vector4> colors)
    {
        using var scope = SuspendLayout();

        foreach (var cell in cells)
        {
            RemoveNode(cell.Container);
            cell.Container.Dispose();
        }

        cells.Clear();

        var spec = ResolvedStyle.CompactColorGrid;

        for (var i = 0; i < colors.Count; i++)
        {
            var index = i;
            var container = new LayerLayoutNode
            {
                Size = spec.SwatchSize
            };

            var swatchNode = new ImageNode
            {
                FillColor = colors[i]
            };
            container.AddNode
            (
                swatchNode,
                new LayoutItemOptions
                {
                    Margin          = 2.0f,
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
                OnSelected = () => SelectColor(index)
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
            cells.Add(new ColorCell(container, frameNode));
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
        ApplyGridStyle(style);
    }

    private void SelectColor(int index)
    {
        SelectedIndex = index;
        OnSelectedChanged?.Invoke(index);
    }

    private void ApplyGridStyle(UIStyle style)
    {
        var spec = style.CompactColorGrid;
        ColumnSpacing = spec.Gap;
        RowSpacing    = spec.Gap;

        foreach (var cell in cells)
            cell.Container.Size = spec.SwatchSize;

        SyncSelectionFrames();
    }

    private void SyncSelectionFrames()
    {
        var spec = ResolvedStyle.CompactColorGrid;

        for (var i = 0; i < cells.Count; i++)
            cells[i].FrameNode.Texture = i == selectedIndex ?
                                             spec.SelectedFrame :
                                             spec.NormalFrame;
    }

    private sealed record ColorCell
    (
        LayerLayoutNode Container,
        ImageNode       FrameNode
    );
}
