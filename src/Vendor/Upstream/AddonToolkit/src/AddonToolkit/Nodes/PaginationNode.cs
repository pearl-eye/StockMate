using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public sealed class PaginationNode : CustomComponentNode
{
    public PaginationNode()
    {
        PreviousPageButtonNode = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            Texture = new TextureSlice
                ("ui/uld/ItemSearch.tex", new Vector2(0.0f, 36.0f), new Vector2(BUTTON_WIDTH, BUTTON_HEIGHT)),
            Size = new Vector2(BUTTON_WIDTH, BUTTON_HEIGHT)
        };
        PreviousPageButtonNode.OnClick = () => OnPreviousPage?.Invoke();

        IndicatorTextNode = new TextNode
        {
            FontType           = FontType.MiedingerMed,
            FontSize           = 14,
            LineSpacing        = 0,
            CharSpacing        = 0,
            AlignmentType      = AlignmentType.Center,
            TextColorID        = 64,
            TextOutlineColorID = 65,
            TextFlags          = TextFlags.Glare,
            Height             = BUTTON_HEIGHT,
            OnStringUpdated    = UpdateLayout,
            IsVisible          = false
        };

        NextPageButtonNode = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            Texture = new TextureSlice
                ("ui/uld/ItemSearch.tex", new Vector2(0.0f, 36.0f), new Vector2(BUTTON_WIDTH, BUTTON_HEIGHT), flipH: true),
            Size = new Vector2(BUTTON_WIDTH, BUTTON_HEIGHT)
        };
        NextPageButtonNode.OnClick = () => OnNextPage?.Invoke();

        LayoutNode = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            ItemSpacing = BUTTON_SPACING,
            Height      = BUTTON_HEIGHT,
            AutoSize    = LayoutAutoSize.Width
        };
        LayoutNode.AddNodes([PreviousPageButtonNode, IndicatorTextNode, NextPageButtonNode]);
        LayoutNode.AttachNode(this);

        UpdateLayout();
    }

    public ButtonNode PreviousPageButtonNode { get; }

    public TextNode IndicatorTextNode { get; }

    public ButtonNode NextPageButtonNode { get; }

    public FlexLayoutNode LayoutNode { get; }

    public Action? OnPreviousPage { get; set; }

    public Action? OnNextPage { get; set; }

    public bool IsDisplayIndicatorText
    {
        get;
        set
        {
            if (field == value) return;

            field = value;

            IndicatorTextNode.IsVisible = value;

            UpdateLayout();
        }
    }

    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (disposing)
        {
            if (isTrackingTextWidth && !IFramework.Instance().IsFrameworkUnloading)
            {
                IFramework.Instance().Update -= OnFrameworkUpdate;
                isTrackingTextWidth          =  false;
            }

            base.Dispose(disposing, isNativeDestructor);
        }
    }

    private void UpdateLayout()
    {
        ApplyTextWidth();

        if (isTrackingTextWidth) return;

        isTrackingTextWidth = true;

        IFramework.Instance().Update += OnFrameworkUpdate;
    }

    private void OnFrameworkUpdate
    (
        IFramework framework
    )
    {
        if (ApplyTextWidth()) return;

        IFramework.Instance().Update -= OnFrameworkUpdate;
        isTrackingTextWidth          =  false;
    }

    private bool ApplyTextWidth()
    {
        var width = (int)IndicatorTextNode.GetTextDrawSize().X;

        if (width == lastMeasuredWidth) return false;

        lastMeasuredWidth = width;

        IndicatorTextNode.Width = width;

        LayoutNode.RecalculateLayout();

        Size = LayoutNode.Size;

        return true;
    }

    private int? lastMeasuredWidth;
    private bool isTrackingTextWidth;

    private const float BUTTON_WIDTH   = 36.0f;
    private const float BUTTON_HEIGHT  = 28.0f;
    private const float BUTTON_SPACING = 9.0f;
}
