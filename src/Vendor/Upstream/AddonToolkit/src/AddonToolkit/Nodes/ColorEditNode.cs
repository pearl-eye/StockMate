using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Addons;
using AddonToolkit.Internal.Parts;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

public class ColorEditNode : CustomComponentNode
{
    private readonly TextNode        labelNode;
    private readonly ColorSquareNode squareNode;

    private ColorPickerAddon? colorPicker;
    private Vector4           committedColor = Vector4.One;

    /// <summary>
    ///     Constructs a <see cref="ColorEditNode" /> instance.
    /// </summary>
    public unsafe ColorEditNode()
    {
        squareNode = new ColorSquareNode();
        squareNode.AttachNode(this);

        labelNode = new TextNode
        {
            AlignmentType = AlignmentType.Left
        };
        labelNode.AttachNode(this);

        squareNode.ShowClickableCursor = true;
        squareNode.AddEvent(AtkEventType.MouseClick, OnClicked);

        labelNode.ShowClickableCursor = true;
        labelNode.AddEvent(AtkEventType.MouseClick, OnClicked);

        CollisionNode.ShowClickableCursor = true;
        CollisionNode.AddEvent(AtkEventType.MouseClick,    OnClicked);
        CollisionNode.AddEvent(AtkEventType.InputReceived, OnInputReceived);
    }

    /// <summary>
    ///     Gets or sets the current color.
    /// </summary>
    public Vector4 CurrentColor
    {
        get => committedColor;
        set
        {
            committedColor   = value;
            squareNode.Color = value;
        }
    }

    /// <summary>
    ///     Gets or sets the string displayed next to the color box.
    /// </summary>
    public ReadOnlySeString String
    {
        get => labelNode.String;
        set => labelNode.String = value;
    }

    /// <summary>
    ///     Gets or sets a color that will be set when the user clicks "Default" in the color picker window.
    /// </summary>
    public Vector4? DefaultColor { get; set; }

    /// <summary>
    ///     Action to be called if the color picker window is closed, or canceled without confirming a new color.
    /// </summary>
    public Action? OnColorCancelled { get; set; }

    /// <summary>
    ///     Action to be called on any color change within the color picker.
    /// </summary>
    /// <remarks>
    ///     Use this to show a preview of what the new colors effect will be, without saving the color.
    ///     You can then use <see cref="OnColorCancelled" /> to restore the original color.
    /// </remarks>
    public Action<Vector4>? OnColorPreviewed { get; set; }

    /// <summary>
    ///     Action to be called when a color is confirmed from the color picker.
    /// </summary>
    public Action<Vector4>? OnColorConfirmed { get; set; }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        squareNode.Size     = new Vector2(Height - 6.0f, Height - 6.0f);
        squareNode.Position = new Vector2(3.0f,          3.0f);

        labelNode.Size     = new Vector2(Width                   - Height - 12.0f, Height);
        labelNode.Position = new Vector2(squareNode.Bounds.Right + 12.0f,          0.0f);
    }

    /// <inheritdoc />
    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (disposing)
        {
            OnColorCancelled = null;
            OnColorPreviewed = null;
            OnColorConfirmed = null;

            colorPicker?.Dispose();
            colorPicker = null;

            base.Dispose(disposing, isNativeDestructor);
        }
    }

    private unsafe void OnInputReceived(AtkEventArgs args)
    {
        if (args.EventType is AtkEventType.InputReceived &&
            (InputId)args.EventData->InputData.InputId is InputId.OK)
            OnClicked();
    }

    private void OnClicked()
    {
        if (colorPicker is { IsOpen: true })
        {
            colorPicker.Close();
            return;
        }

        colorPicker?.Dispose();
        colorPicker = new ColorPickerAddon
        {
            InternalName = "ColorPicker",
            Title        = String.ToString(),
            DefaultColor = DefaultColor,
            InitialColor = committedColor
        };

        colorPicker?.OnColorPreviewed = color =>
        {
            squareNode.Color = color;
            OnColorPreviewed?.Invoke(color);
        };

        colorPicker?.OnColorCancelled = () =>
        {
            squareNode.Color = committedColor;
            OnColorCancelled?.Invoke();
        };

        colorPicker?.OnColorConfirmed = color =>
        {
            CurrentColor = color;
            OnColorConfirmed?.Invoke(color);
        };

        colorPicker?.Toggle();
    }
}
