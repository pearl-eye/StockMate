using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>纵向步骤向导节点，管理步骤条目展示、当前激活步骤与点击切换事件。</summary>
public class StepProgressNode : FlexLayoutNode
{
    private readonly List<StepRow> rows = [];
    private          int           activeIndex;

    /// <summary>构造一个纵向步骤向导节点。</summary>
    public StepProgressNode()
    {
        Orientation = LayoutOrientation.Vertical;
        CrossAlign  = LayoutAlignment.Stretch;
        ItemSpacing = 2.0f;
        AutoSize    = LayoutAutoSize.Height;
    }

    /// <summary>获取或设置当前激活步骤索引。</summary>
    public int ActiveIndex
    {
        get => activeIndex;
        set
        {
            if (rows.Count == 0)
            {
                activeIndex = 0;
                return;
            }

            var clamped = Math.Clamp(value, 0, rows.Count - 1);
            if (activeIndex == clamped)
                return;

            activeIndex = clamped;
            SyncActiveStates();
        }
    }

    /// <summary>用户点击某一步骤条目时触发的回调。</summary>
    public Action<int>? OnStepSelected { get; set; }

    /// <summary>设置步骤标题列表并重建步骤条目。</summary>
    public void SetSteps(IReadOnlyList<ReadOnlySeString> steps)
    {
        using var scope = SuspendLayout();

        foreach (var row in rows)
        {
            RemoveNode(row.Container);
            row.Container.Dispose();
        }

        rows.Clear();

        var spec = ResolvedStyle.StepProgress;

        for (var i = 0; i < steps.Count; i++)
        {
            var index = i;
            var container = new LayerLayoutNode
            {
                Height  = spec.ItemHeight,
                Padding = new LayoutEdges(10.0f, 0.0f, 10.0f, 0.0f)
            };

            var activeBackground = new NineGridNode
            {
                NineGrid  = spec.ActiveBackground,
                IsVisible = false
            };
            container.BackgroundNode = activeBackground;

            var contentRow = new FlexLayoutNode
            {
                Orientation = LayoutOrientation.Horizontal,
                CrossAlign  = LayoutAlignment.Center,
                ItemSpacing = 6.0f,
                AutoSize    = LayoutAutoSize.Height
            };

            var indicator = new ImageNode
            {
                Texture = spec.Indicator,
                Size    = spec.IndicatorSize
            };
            contentRow.AddNode(indicator);

            var label = new TextNode
            {
                String = steps[i],
                Role   = spec.LabelRole
            };
            contentRow.AddNode
            (
                label,
                new LayoutItemOptions
                {
                    Width = LayoutLength.Star
                }
            );

            container.AddNode
            (
                contentRow,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Stretch,
                    VerticalAlign   = LayoutAlignment.Center
                }
            );

            var hitNode = new CustomComponentNode
            {
                Size       = Vector2.Zero,
                OnSelected = () => SelectStep(index)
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
            rows.Add(new StepRow(container, activeBackground, indicator, label));
        }

        activeIndex = rows.Count == 0 ?
                          0 :
                          Math.Clamp(activeIndex, 0, rows.Count - 1);
        SyncActiveStates();
    }

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    private void SelectStep(int index)
    {
        ActiveIndex = index;
        OnStepSelected?.Invoke(index);
    }

    private void ApplyStyle(UIStyle style)
    {
        var spec = style.StepProgress;

        foreach (var row in rows)
        {
            row.Container.Height          = spec.ItemHeight;
            row.ActiveBackground.NineGrid = spec.ActiveBackground;
            row.Indicator.Texture         = spec.Indicator;
            row.Indicator.Size            = spec.IndicatorSize;
        }

        SyncActiveStates();
    }

    private void SyncActiveStates()
    {
        var spec = ResolvedStyle.StepProgress;

        for (var i = 0; i < rows.Count; i++)
        {
            var isActive = i == activeIndex;
            rows[i].ActiveBackground.IsVisible = isActive;
            rows[i].Indicator.Alpha = isActive ?
                                          1.0f :
                                          0.45f;
            rows[i].Label.Role = isActive ?
                                     spec.ActiveLabelRole :
                                     spec.LabelRole;
        }
    }

    private sealed record StepRow
    (
        LayerLayoutNode Container,
        NineGridNode    ActiveBackground,
        ImageNode       Indicator,
        TextNode        Label
    );
}
