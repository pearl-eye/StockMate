using System.Numerics;
using AddonToolkit.Nodes;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     用于在大地图上渲染图标或自定义纹理（并可附带文本标签）的地图标记节点。
/// </summary>
public class MapMarkerNode : MapOverlayNode
{
    private MarkerVisualKind       visualKind;
    private uint?                  iconID;
    private TextureSlice?          textureSlice;
    private IDalamudTextureWrap?   texture;
    private string?                texturePath;
    private MapMarkerLabelPosition labelPosition = MapMarkerLabelPosition.Bottom;
    private float                  labelOffset   = DEFAULT_LABEL_OFFSET;

    /// <summary>
    ///     初始化一个新的 <see cref="MapMarkerNode" /> 实例。
    /// </summary>
    public MapMarkerNode() =>
        Size = new Vector2(DEFAULT_MARKER_SIZE, DEFAULT_MARKER_SIZE);

    /// <summary>
    ///     获取或设置该标记显示的游戏图标 ID；赋值后会自动替换其他纹理来源。
    /// </summary>
    public uint? IconID
    {
        get => iconID;
        set
        {
            iconID = value;

            if (value is null)
            {
                if (visualKind is MarkerVisualKind.Icon)
                    ClearVisualNode();

                return;
            }

            textureSlice = null;
            texture      = null;
            texturePath  = null;

            var target = EnsureVisualNode(MarkerVisualKind.Icon, fitTexture: true);
            target.IconID = value.Value;
        }
    }

    /// <summary>
    ///     获取或设置该标记显示的 ULD 纹理切片；赋值后会自动替换其他纹理来源。
    /// </summary>
    public TextureSlice? TextureSlice
    {
        get => textureSlice;
        set
        {
            textureSlice = value;

            if (value is null)
            {
                if (visualKind is MarkerVisualKind.Slice)
                    ClearVisualNode();

                return;
            }

            iconID      = null;
            texture     = null;
            texturePath = null;

            var target = EnsureVisualNode(MarkerVisualKind.Slice, fitTexture: false);
            target.Texture = value.Value;
        }
    }

    /// <summary>
    ///     获取或设置该标记显示的 Dalamud 纹理包装对象；赋值后会自动替换其他纹理来源。
    /// </summary>
    public IDalamudTextureWrap? Texture
    {
        get => texture;
        set
        {
            texture = value;

            if (value is null)
            {
                if (visualKind is MarkerVisualKind.TextureWrap)
                    ClearVisualNode();

                return;
            }

            iconID       = null;
            textureSlice = null;
            texturePath  = null;

            var target = EnsureVisualNode(MarkerVisualKind.TextureWrap, fitTexture: true);
            target.LoadTexture(value);
        }
    }

    /// <summary>
    ///     获取或设置该标记加载的纹理文件路径或游戏资源路径；赋值后会自动替换其他纹理来源。
    /// </summary>
    public string? TexturePath
    {
        get => texturePath;
        set
        {
            texturePath = value;

            if (string.IsNullOrEmpty(value))
            {
                if (visualKind is MarkerVisualKind.TexturePath)
                    ClearVisualNode();

                return;
            }

            iconID       = null;
            textureSlice = null;
            texture      = null;

            var target = EnsureVisualNode(MarkerVisualKind.TexturePath, fitTexture: true);
            target.TexturePath = value;
        }
    }

    /// <summary>
    ///     获取或设置附着在图标旁边的辅助文本标签。
    /// </summary>
    public ReadOnlySeString Label
    {
        get;
        set
        {
            field = value;

            if (value.IsEmpty)
            {
                LabelNode?.IsVisible = false;
                return;
            }

            var target = EnsureLabelNode();
            target.String    = value;
            target.IsVisible = true;
            UpdateLabelLayout();
        }
    }

    /// <summary>
    ///     获取或设置辅助文本标签相对于图标的排布方位。
    /// </summary>
    public MapMarkerLabelPosition LabelPosition
    {
        get => labelPosition;
        set
        {
            if (labelPosition == value)
                return;

            labelPosition = value;
            UpdateLabelLayout();
        }
    }

    /// <summary>
    ///     获取或设置辅助文本标签与图标之间的像素间距。
    /// </summary>
    public float LabelOffset
    {
        get => labelOffset;
        set
        {
            if (labelOffset.Equals(value))
                return;

            labelOffset = value;
            UpdateLabelLayout();
        }
    }

    /// <summary>
    ///     获取内部用于渲染图标的 <see cref="ImageNode" />（尚未设置纹理来源时为 <see langword="null" />）。
    /// </summary>
    public ImageNode? IconNode { get; private set; }

    /// <summary>
    ///     获取内部用于渲染辅助标签的 <see cref="TextNode" />（尚未设置标签时为 <see langword="null" />）。
    /// </summary>
    public TextNode? LabelNode { get; private set; }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        SyncVisualNodeBounds();
        UpdateLabelLayout();
    }

    private ImageNode EnsureVisualNode
    (
        MarkerVisualKind targetKind,
        bool             fitTexture
    )
    {
        if (IconNode is not null && visualKind == targetKind)
            return IconNode;

        ClearVisualNode();

        visualKind = targetKind;
        IconNode = new ImageNode
        {
            FitTexture = fitTexture
        };
        SyncVisualNodeBounds();
        IconNode.AttachNode(this);
        return IconNode;
    }

    private void ClearVisualNode()
    {
        IconNode?.Dispose();
        IconNode   = null;
        visualKind = MarkerVisualKind.None;
    }

    private void SyncVisualNodeBounds()
    {
        if (IconNode is null)
            return;

        IconNode.Size     = Size;
        IconNode.Origin   = Size * 0.5f;
        IconNode.Position = Vector2.Zero;
    }

    private TextNode EnsureLabelNode()
    {
        if (LabelNode is not null)
            return LabelNode;

        LabelNode = new TextNode
        {
            FontSize      = DEFAULT_LABEL_FONT_SIZE,
            AlignmentType = AlignmentType.Center,
            TextFlags     = TextFlags.Edge
        };
        LabelNode.AttachNode(this);
        return LabelNode;
    }

    private void UpdateLabelLayout()
    {
        if (LabelNode is null || !LabelNode.IsVisible)
            return;

        var measured = LabelNode.GetTextDrawSize();
        LabelNode.Size   = new Vector2(MathF.Ceiling(measured.X) + LABEL_PADDING_X, MathF.Ceiling(measured.Y) + LABEL_PADDING_Y);
        LabelNode.Origin = LabelNode.Size * 0.5f;

        LabelNode.Position = labelPosition switch
        {
            MapMarkerLabelPosition.Top   => new Vector2((Size.X - LabelNode.Width) * 0.5f, -LabelNode.Height - labelOffset),
            MapMarkerLabelPosition.Left  => new Vector2(-LabelNode.Width                                     - labelOffset, (Size.Y - LabelNode.Height) * 0.5f),
            MapMarkerLabelPosition.Right => new Vector2(Size.X                                               + labelOffset, (Size.Y - LabelNode.Height) * 0.5f),
            _                            => new Vector2((Size.X - LabelNode.Width) * 0.5f, Size.Y + labelOffset)
        };
    }

    private enum MarkerVisualKind
    {
        None,
        Icon,
        Slice,
        TextureWrap,
        TexturePath
    }

    #region 常量

    private const float DEFAULT_MARKER_SIZE     = 32f;
    private const float DEFAULT_LABEL_OFFSET    = 2f;
    private const uint  DEFAULT_LABEL_FONT_SIZE = 12;
    private const float LABEL_PADDING_X         = 4f;
    private const float LABEL_PADDING_Y         = 2f;

    #endregion
}
