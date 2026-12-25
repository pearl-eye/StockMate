using System.Numerics;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     用于在大地图指定坐标处独立显示文本标注的地图覆盖节点。
/// </summary>
public class MapTextNode : MapOverlayNode
{
    private bool autoSize = true;

    /// <summary>
    ///     初始化一个新的 <see cref="MapTextNode" /> 实例。
    /// </summary>
    public MapTextNode()
    {
        VisibilityMode = MapOverlayVisibilityMode.FollowMapText;

        TextNode = new TextNode
        {
            FontSize      = DEFAULT_FONT_SIZE,
            AlignmentType = AlignmentType.Center,
            TextFlags     = TextFlags.Edge
        };
        TextNode.AttachNode(this);
    }

    /// <summary>
    ///     获取底层用于渲染文本的 <see cref="TextNode" /> 实例。
    /// </summary>
    public TextNode TextNode { get; }

    /// <summary>
    ///     获取或设置要显示的地图文本内容。
    /// </summary>
    public ReadOnlySeString Text
    {
        get => TextNode.String;
        set
        {
            TextNode.String = value;
            UpdateMeasuredSize();
        }
    }

    /// <summary>
    ///     获取或设置字体类型。
    /// </summary>
    public FontType FontType
    {
        get => TextNode.FontType;
        set
        {
            TextNode.FontType = value;
            UpdateMeasuredSize();
        }
    }

    /// <summary>
    ///     获取或设置字号大小。
    /// </summary>
    public uint FontSize
    {
        get => TextNode.FontSize;
        set
        {
            TextNode.FontSize = value;
            UpdateMeasuredSize();
        }
    }

    /// <summary>
    ///     获取或设置文本主颜色。
    /// </summary>
    public Vector4 TextColor
    {
        get => TextNode.TextColor;
        set => TextNode.TextColor = value;
    }

    /// <summary>
    ///     获取或设置文本描边颜色。
    /// </summary>
    public Vector4 TextOutlineColor
    {
        get => TextNode.TextOutlineColor;
        set => TextNode.TextOutlineColor = value;
    }

    /// <summary>
    ///     获取或设置文本对齐方式。
    /// </summary>
    public AlignmentType AlignmentType
    {
        get => TextNode.AlignmentType;
        set => TextNode.AlignmentType = value;
    }

    /// <summary>
    ///     获取或设置文本渲染标志（如描边、自动换行等）。
    /// </summary>
    public TextFlags TextFlags
    {
        get => TextNode.TextFlags;
        set
        {
            TextNode.TextFlags = value;
            UpdateMeasuredSize();
        }
    }

    /// <summary>
    ///     获取或设置行间距。
    /// </summary>
    public uint LineSpacing
    {
        get => TextNode.LineSpacing;
        set
        {
            TextNode.LineSpacing = value;
            UpdateMeasuredSize();
        }
    }

    /// <summary>
    ///     获取或设置是否根据文本测量尺寸自动调整节点宽高，默认为 <see langword="true" />。
    /// </summary>
    public bool AutoSize
    {
        get => autoSize;
        set
        {
            if (autoSize == value)
                return;

            autoSize = value;

            if (autoSize)
                UpdateMeasuredSize();
        }
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        TextNode.Size     = Size;
        TextNode.Position = Vector2.Zero;
    }

    private void UpdateMeasuredSize()
    {
        if (!autoSize)
            return;

        var measured = TextNode.GetTextDrawSize();
        Size = new Vector2(MathF.Ceiling(measured.X) + TEXT_PADDING_X, MathF.Ceiling(measured.Y) + TEXT_PADDING_Y);
    }

    #region 常量

    private const uint  DEFAULT_FONT_SIZE = 14;
    private const float TEXT_PADDING_X    = 4f;
    private const float TEXT_PADDING_Y    = 2f;

    #endregion
}
