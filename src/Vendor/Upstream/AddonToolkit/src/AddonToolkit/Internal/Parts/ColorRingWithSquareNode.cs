using System.Numerics;
using AddonToolkit.Nodes;
using Dalamud.Interface;
using FFXIVClientStructs.Expansion.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class ColorRingWithSquareNode : CustomComponentNode
{
    private AtkEventHandle? squareDragHandle;

    private bool isRingDrag;
    private bool isSquareDrag;

    public ColorRingWithSquareNode()
    {

        ColorGradientSquare = new ColorGradientSquare
        {
            DrawFlags = DrawFlags.UseTransformedCollision
        };
        ColorGradientSquare.AttachNode(this);

        ColorRingNode = new ImageNode
        {
            TexturePath    = AddonToolkitLibrary.GetAssetPath("color_ring.webp"),
            FitTexture     = true,
            ImageNodeFlags = ImageNodeFlags.FlipV
        };
        ColorRingNode.AttachNode(this);

        ColorRingSelectorNode = new ImageNode
        {
            TexturePath   = AddonToolkitLibrary.GetAssetPath("color_ring_selector.webp"),
            FitTexture    = true,
            MultiplyColor = new Vector3(1.0f, 0.0f, 0.0f)
        };
        ColorRingSelectorNode.AttachNode(this);

        AddEvent(AtkEventType.MouseDown, OnMouseDown);
        AddEvent(AtkEventType.MouseUp,   OnMouseUp);
        AddEvent(AtkEventType.MouseMove, OnMouseMove);
        AddEvent(AtkEventType.MouseOut,  OnMouseOut);
    }

    public ColorGradientSquare ColorGradientSquare { get; }

    public ImageNode ColorRingNode { get; }

    public ImageNode ColorRingSelectorNode { get; }

    public Action<float>? OnHueChanged { get; init; }

    public Action<float>? OnSaturationChanged { get; init; }

    public Action<float>? OnValueChanged { get; init; }

    public override float RotationDegrees
    {
        get => ColorGradientSquare.RotationDegrees;
        set
        {
            ColorGradientSquare.RotationDegrees   = value + 45.0f;
            ColorRingSelectorNode.RotationDegrees = value;
        }
    }

    public ColorHelpers.HsvaColor SelectorColor
    {
        get => ColorRingSelectorNode.MultiplyColorHsva;
        set => ColorRingSelectorNode.MultiplyColorHsva = value;
    }

    public ColorHelpers.HsvaColor SquareColor
    {
        get => ColorGradientSquare.MultiplyColorHsva;
        set => ColorGradientSquare.MultiplyColorHsva = value with
        {
            S = 1.0f,
            V = 1.0f
        };
    }

    public ColorHelpers.HsvaColor SquareSaturationValue
    {
        get => ColorGradientSquare.MultiplyColorHsva;
        set => ColorGradientSquare.ColorDotPosition = new Vector2
                   (ColorGradientSquare.Width * value.S, ColorGradientSquare.Height - (ColorGradientSquare.Height * value.V));
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        ColorGradientSquare.Size            = Vector2.Max(Vector2.Zero, (Size * 0.5f) - new Vector2(24.0f, 24.0f));
        ColorGradientSquare.Position        = (Size * 0.25f) + new Vector2(12.0f, 12.0f);
        ColorGradientSquare.RotationDegrees = 45.0f;

        ColorRingNode.Size           = Size;
        ColorRingSelectorNode.Size   = Size;
        ColorRingSelectorNode.Origin = Size * 0.5f;
    }

    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (disposing)
        {
            squareDragHandle?.Dispose();
            squareDragHandle = null;
            base.Dispose(disposing, isNativeDestructor);
        }
    }

    private bool IsRingClicked(AtkEventData* data)
    {
        var clickPosition = data->MousePosition;
        var scale = ParentAddon is not null ?
                        ParentAddon->Scale :
                        1.0f;
        var center         = ColorRingNode.ScreenPosition + (ColorRingNode.Size * scale * 0.5f);
        var distance       = Vector2.Distance(clickPosition, center);
        var scaledDistance = distance / (Width * scale / 256.0f);

        return scaledDistance is >= 82.0f and <= 99.0f;
    }

    private float GetRingClickAngle(AtkEventData* data)
    {
        var clickPosition = data->MousePosition;
        var scale = ParentAddon is not null ?
                        ParentAddon->Scale :
                        1.0f;
        var center           = ColorRingNode.ScreenPosition + (ColorRingNode.Size * scale * 0.5f);
        var relativePosition = clickPosition                - center;
        return MathF.Atan2(relativePosition.Y, relativePosition.X) * 180.0f / MathF.PI;
    }

    private void OnMouseDown(AtkEventArgs args)
    {
        var atkEventData = args.EventData;

        if (ColorGradientSquare.CheckCollision(atkEventData))
        {
            UpdateSquareColor(atkEventData->MousePosition);

            if (!isSquareDrag)
            {
                isSquareDrag = true;
                squareDragHandle = AtkEventManager.Instance().RegisterViewport
                (
                    [AtkEventType.MouseMove, AtkEventType.MouseUp],
                    SquareEventHandler,
                    ColorGradientSquare
                );
            }
        }

        if (IsRingClicked(atkEventData))
        {
            isRingDrag = true;
            UpdateRingColor(atkEventData);
        }
    }

    private void OnMouseMove(AtkEventArgs args)
    {
        if (isRingDrag &&
            !isSquareDrag)
            UpdateRingColor(args.EventData);
    }

    private void OnMouseUp()
    {
        isRingDrag   = false;
        isSquareDrag = false;
    }

    private void OnMouseOut()
    {
        isRingDrag   = false;
        isSquareDrag = false;
    }

    private void UpdateRingColor(AtkEventData* data)
    {
        var angle = GetRingClickAngle(data);

        if (angle < 0.0f)
            angle += 360.0f;

        OnHueChanged?.Invoke(angle / 360.0f);
    }

    private void UpdateSquareColor(Vector2 clickPosition)
    {
        var scale = ParentAddon is not null ?
                        ParentAddon->Scale :
                        1.0f;
        var center = ScreenPosition + ((ColorGradientSquare.Position + ColorGradientSquare.Origin) * scale);

        var relativePosition = clickPosition - center;
        var rotatedPoint     = RotatePoint(relativePosition / scale, Vector2.Zero, -ColorGradientSquare.RotationDegrees) / ColorGradientSquare.Scale;

        var xClamped = Math.Clamp(rotatedPoint.X, -ColorGradientSquare.Width  * 0.5f, ColorGradientSquare.Width  * 0.5f);
        var yClamped = Math.Clamp(rotatedPoint.Y, -ColorGradientSquare.Height * 0.5f, ColorGradientSquare.Height * 0.5f);

        ColorGradientSquare.ColorDotPosition = new Vector2(xClamped, yClamped) + ColorGradientSquare.Origin;

        var saturation = ColorGradientSquare.ColorDotPosition.X / ColorGradientSquare.Width;
        var lightness  = 1.0f - (ColorGradientSquare.ColorDotPosition.Y / ColorGradientSquare.Height);

        OnSaturationChanged?.Invoke(saturation);
        OnValueChanged?.Invoke(lightness);
    }

    private void SquareEventHandler(AtkEventArgs args)
    {
        switch (args.EventType)
        {
            case AtkEventType.MouseMove when isSquareDrag && !isRingDrag:
                UpdateSquareColor(new Vector2(args.EventData->MouseData.PosX, args.EventData->MouseData.PosY));
                break;

            case AtkEventType.MouseUp:
                isSquareDrag = false;
                squareDragHandle?.Dispose();
                squareDragHandle = null;
                break;
        }
    }

    private static Vector2 RotatePoint
    (
        Vector2 pointToRotate,
        Vector2 centerPoint,
        float   angleInDegrees
    )
    {
        var angleInRadians = angleInDegrees * (MathF.PI / 180.0f);
        var cosTheta       = MathF.Cos(angleInRadians);
        var sinTheta       = MathF.Sin(angleInRadians);
        return new Vector2
        {
            X = (cosTheta * (pointToRotate.X - centerPoint.X)) - (sinTheta * (pointToRotate.Y - centerPoint.Y)) + centerPoint.X,
            Y = (sinTheta * (pointToRotate.X - centerPoint.X)) + (cosTheta * (pointToRotate.Y - centerPoint.Y)) + centerPoint.Y
        };
    }
}
