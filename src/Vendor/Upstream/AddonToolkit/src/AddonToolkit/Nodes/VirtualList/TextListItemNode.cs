using AddonToolkit.Interfaces;
using AddonToolkit.Styles;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public class TextListItemNode<T> : ListItemNode<T>, IListItemNode
{
    public TextListItemNode()
    {
        Label = new TextNode
        {
            AlignmentType = AlignmentType.Left,
            Role          = UITextRole.Body
        };
        Label.AddTextFlags(TextFlags.Ellipsis);
        AddNode(Label);
    }

    public static float ItemHeight => ROW_HEIGHT;

    public TextNode Label { get; }

    protected override void SetNodeData(T itemData)
    {
        if (ReferenceData is Action<TextListItemNode<T>, T> binder)
            binder(this, itemData);
        else
            Label.String = itemData?.ToString() ?? string.Empty;
    }

    #region 常量

    private const float ROW_HEIGHT = 28.0f;

    #endregion
}
