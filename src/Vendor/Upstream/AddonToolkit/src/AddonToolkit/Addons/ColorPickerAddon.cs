using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;

namespace AddonToolkit.Addons;

/// <summary>
///     Prebuilt Color Picker window with color wheel, color gradiant square, and alpha siders.
/// </summary>
public class ColorPickerAddon : NativeAddon
{
    private ColorHelpers.HsvaColor initialHsva;

    private Vector4 initialRgba;

    private bool isCancelClicked;

    /// <summary>
    ///     Gets or sets the action that is called when the color is changed, but not confirmed or canceled.
    /// </summary>
    public Action<Vector4>? OnColorPreviewed { get; set; }

    /// <summary>
    ///     Gets or sets the action that is called when the color is changed, but not confirmed or canceled.
    /// </summary>
    public Action<ColorHelpers.HsvaColor>? OnHsvaColorPreviewed { get; set; }

    /// <summary>
    ///     Gets or sets the action that is called when the color is confirmed.
    /// </summary>
    public Action<Vector4>? OnColorConfirmed { get; set; }

    /// <summary>
    ///     Gets or sets the action that is called when the color is confirmed.
    /// </summary>
    public Action<ColorHelpers.HsvaColor>? OnHsvaColorConfirmed { get; set; }

    /// <summary>
    ///     Gets or sets an action to be called when the color is canceled.
    /// </summary>
    public Action? OnColorCancelled { get; set; }

    /// <summary>
    ///     Gets or sets the default color as HSVA to reset to when 'Default' is clicked.
    /// </summary>
    public ColorHelpers.HsvaColor? DefaultHsvaColor { get; set; }

    /// <summary>
    ///     Gets or sets the default color as RGBA to reset to when 'Default' is clicked.
    /// </summary>
    public Vector4? DefaultColor
    {
        get;
        set
        {
            field = value;
            DefaultHsvaColor = value is null ?
                                   null :
                                   ColorHelpers.RgbaToHsv(value.Value);
        }
    }

    /// <summary>
    ///     Gets or sets the initial color when this window is opened.
    /// </summary>
    public Vector4 InitialColor
    {
        get => ColorHelpers.HsvToRgb(InitialHsvaColor);
        set => InitialHsvaColor = ColorHelpers.RgbaToHsv(value);
    }

    /// <summary>
    ///     Gets or sets the initial color as HSVA when this window is opened.
    /// </summary>
    public ColorHelpers.HsvaColor InitialHsvaColor { get; set; }
        = ColorHelpers.RgbaToHsv(new Vector4(1.0f, 0.0f, 0.0f, 1.0f));

    private ColorPickerNode? ColorPicker         { get; set; }
    private SeparatorNode?   HorizontalLine      { get; set; }
    private ButtonNode?      ConfirmButton       { get; set; }
    private ButtonNode?      DefaultColorPreview { get; set; }
    private ButtonNode?      CancelButton        { get; set; }

    protected override unsafe void OnSetup
    (
        AtkUnitBase*   addon,
        Span<AtkValue> atkValueSpan
    )
    {
        SetWindowSize(new Vector2(400.0f, 425.0f));

        isCancelClicked = false;
        initialHsva     = InitialHsvaColor;
        initialRgba     = ColorHelpers.HsvToRgb(initialHsva);

        var rootLayer = new LayerLayoutNode
        {
            Position = ContentStartPosition,
            Size     = ContentSize
        };

        using (rootLayer.SuspendLayout())
        {
            ColorPicker = new ColorPickerNode();
            rootLayer.AddNode(ColorPicker);

            ColorPicker.ColorPreviewed     += hsva => OnHsvaColorPreviewed?.Invoke(hsva);
            ColorPicker.RgbaColorPreviewed += rgba => OnColorPreviewed?.Invoke(rgba);

            ColorPicker.SetColor(initialRgba);

            HorizontalLine = new SeparatorNode
            {
                Height = 2.0f
            };
            rootLayer.AddNode
            (
                HorizontalLine,
                new LayoutItemOptions
                {
                    Margin        = new LayoutEdges(2.0f, 0.0f, 2.0f, 38.0f),
                    VerticalAlign = LayoutAlignment.End
                }
            );

            ConfirmButton = new ButtonNode
            {
                Size      = new Vector2(100.0f, 24.0f),
                TextID    = 572,
                SheetType = NodeData.SheetType.Addon,
                OnClick   = OnConfirmClicked
            };
            rootLayer.AddNode
            (
                ConfirmButton,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.Start,
                    VerticalAlign   = LayoutAlignment.End
                }
            );

            if (DefaultHsvaColor is { } defaultColor)
            {
                DefaultColorPreview = new ButtonNode
                {
                    Size      = new Vector2(100.0f, 24.0f),
                    TextID    = 1311,
                    SheetType = NodeData.SheetType.Addon,
                    OnClick   = OnDefaultClicked
                };
                DefaultColorPreview.LabelNode.TextColor = ColorHelpers.HsvToRgb(defaultColor);
                rootLayer.AddNode
                (
                    DefaultColorPreview,
                    new LayoutItemOptions
                    {
                        HorizontalAlign = LayoutAlignment.Center,
                        VerticalAlign   = LayoutAlignment.End
                    }
                );
            }

            CancelButton = new ButtonNode
            {
                Size      = new Vector2(100.0f, 24.0f),
                TextID    = 2,
                SheetType = NodeData.SheetType.Addon,
                OnClick   = OnCancelClicked
            };
            rootLayer.AddNode
            (
                CancelButton,
                new LayoutItemOptions
                {
                    HorizontalAlign = LayoutAlignment.End,
                    VerticalAlign   = LayoutAlignment.End
                }
            );
        }

        rootLayer.AttachNode(this);
    }

    /// <inheritdoc />
    protected override unsafe void OnFinalize
    (
        AtkUnitBase* addon
    )
    {
        base.OnFinalize(addon);

        ColorPicker         = null;
        HorizontalLine      = null;
        ConfirmButton       = null;
        DefaultColorPreview = null;
        CancelButton        = null;
    }

    /// <inheritdoc />
    protected override unsafe void OnHide
    (
        AtkUnitBase* addon
    )
    {
        if (!isCancelClicked)
        {
            OnHsvaColorPreviewed?.Invoke(initialHsva);
            OnColorPreviewed?.Invoke(initialRgba);

            OnColorCancelled?.Invoke();
        }
    }

    private void OnConfirmClicked()
    {
        if (ColorPicker is null) return;

        var hsva = ColorPicker.CurrentColor;
        var rgba = ColorHelpers.HsvToRgb(hsva);

        isCancelClicked = true;
        Close();

        OnColorConfirmed?.Invoke(rgba);
        OnHsvaColorConfirmed?.Invoke(hsva);
    }

    private void OnDefaultClicked()
    {
        if (ColorPicker is null) return;

        if (DefaultHsvaColor is { } defaultColor)
            ColorPicker.SetColor(defaultColor);
    }

    private void OnCancelClicked()
    {
        isCancelClicked = true;

        OnHsvaColorPreviewed?.Invoke(initialHsva);
        OnColorPreviewed?.Invoke(initialRgba);

        OnColorCancelled?.Invoke();
        Close();
    }
}
