using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Presets;

/// <summary>游戏原生操作提示胶囊预设（OperationGuide.tex 九宫格底板与居中操作提示文本）。</summary>
public sealed class OperationGuideNode : LayerLayoutNode
{
    /// <summary>构造一个游戏原生操作提示胶囊预设节点。</summary>
    public OperationGuideNode()
    {
        Padding = new LayoutEdges(14.0f, 4.0f, 14.0f, 4.0f);

        using var scope = SuspendLayout();

        var backgroundNode = new NineGridNode
        {
            NineGrid = GUIDE_SPEC
        };
        BackgroundNode = backgroundNode;

        Label = new TextNode
        {
            AlignmentType = AlignmentType.Center,
            Role          = UITextRole.Button,
            TextFlags     = TextFlags.Edge | TextFlags.AutoAdjustNodeSize
        };
        AddNode
        (
            Label,
            new LayoutItemOptions
            {
                HorizontalAlign = LayoutAlignment.Center,
                VerticalAlign   = LayoutAlignment.Center
            }
        );

        Size = new Vector2(120.0f, 28.0f);
    }

    /// <summary>操作提示文字节点。</summary>
    public TextNode Label { get; }

    /// <summary>获取或设置操作提示显示文本。</summary>
    public ReadOnlySeString Text
    {
        get => Label.String;
        set
        {
            Label.String = value;
            RecalculateLayout();
        }
    }

    #region 常量

    private static readonly NineGridSpec GUIDE_SPEC = NineGridSpec.Single
    (
        "ui/uld/OperationGuide.tex",
        Vector2.Zero,
        new Vector2(60.0f, 28.0f),
        new Vector4(13.0f, 13.0f, 20.0f, 20.0f)
    );

    #endregion
}
