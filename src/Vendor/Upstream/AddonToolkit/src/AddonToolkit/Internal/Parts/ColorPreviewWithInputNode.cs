using System.Globalization;
using System.Numerics;
using AddonToolkit.Nodes;
using Dalamud.Interface;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Internal.Parts;

internal sealed class ColorPreviewWithInput : ResNode
{
    public ColorPreviewWithInput()
    {
        ColorSquareNode = new ColorSquareNode();
        ColorSquareNode.AttachNode(this);

        ColorInputNode = new TextInputNode
        {
            AutoSelectAll   = true,
            OnInputComplete = OnTextInputComplete
        };
        ColorInputNode.AttachNode(this);
    }

    public ColorSquareNode ColorSquareNode { get; }

    public TextInputNode ColorInputNode { get; }

    public Action<ColorHelpers.HsvaColor>? OnHsvaColorChanged { get; set; }

    public Action<Vector4>? OnColorChanged { get; set; }

    public ReadOnlySeString String
    {
        get => ColorInputNode.String;
        set => ColorInputNode.String = value;
    }

    public override Vector4 Color
    {
        get => ColorSquareNode.Color;
        set
        {
            ColorSquareNode.Color = value;
            UpdateColorText();
        }
    }

    public override ColorHelpers.HsvaColor ColorHsva
    {
        get => ColorSquareNode.ColorHsva;
        set
        {
            ColorSquareNode.ColorHsva = value;
            UpdateColorText();
        }
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        ColorSquareNode.Size     = new Vector2(Height, Height);
        ColorSquareNode.Position = Vector2.Zero;

        ColorInputNode.Size     = Vector2.Max(Vector2.Zero, new Vector2(Width - Height - 8.0f, Height - 2.0f));
        ColorInputNode.Position = new Vector2(Height + 8.0f, 1.0f);
    }

    private void OnTextInputComplete(ReadOnlySeString obj)
    {
        var str = obj.ToString();

        if (string.IsNullOrEmpty(str) ||
            !str.StartsWith('#'))
            return;

        var hexString = str.TrimStart('#');

        if (hexString.Length != 6 &&
            hexString.Length != 8)
            return;

        const NumberStyles STYLE   = NumberStyles.HexNumber;
        var                culture = CultureInfo.InvariantCulture;

        if (!byte.TryParse(hexString[..2], STYLE, culture, out var r))
            return;

        if (!byte.TryParse(hexString[2..4], STYLE, culture, out var g))
            return;

        if (!byte.TryParse(hexString[4..6], STYLE, culture, out var b))
            return;

        byte a = 255;

        if (hexString.Length == 8 &&
            !byte.TryParse(hexString[6..8], STYLE, culture, out a))
            return;

        var newColor = new Vector4(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);

        Color = newColor;
        OnColorChanged?.Invoke(newColor);
        OnHsvaColorChanged?.Invoke(ColorHelpers.RgbaToHsv(newColor));
    }

    private void UpdateColorText() =>
        ColorInputNode.String = $"#{(int)(Color.X * 255):X2}{(int)(Color.Y * 255):X2}{(int)(Color.Z * 255):X2}{(int)(Color.W * 255):X2}";
}
