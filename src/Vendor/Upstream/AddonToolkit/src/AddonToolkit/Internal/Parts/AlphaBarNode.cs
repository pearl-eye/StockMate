using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Presets;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkEventManager = AddonToolkit.Services.AtkEventManager;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class AlphaBarNode : LayerLayoutNode
{
    private AtkEventHandle? alphaDragHandle;
    private bool            isAlphaDragging;

    public AlphaBarNode()
    {
        using var scope = SuspendLayout();

        AlphaBarBackgroundNode = NodePresets.CreateAlphaBackground();
        AddNode(AlphaBarBackgroundNode);

        AlphaBarGradientNode = new ImageNode
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath("VerticalGradient_WhiteToAlpha.webp"),
            FitTexture  = true
        };
        AddNode(AlphaBarGradientNode);
        AlphaBarGradientNode.AddEvent(AtkEventType.MouseDown, OnAlphaBarMouseDown);

        AlphaBarSelectorNode = new ImageNode
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath("alpha_selector.webp"),
            FitTexture  = true,
            Height      = 10.0f
        };
        AddNode
        (
            AlphaBarSelectorNode,
            new LayoutItemOptions
            {
                Margin        = LayoutEdges.Horizontal(-2.0f, -2.0f),
                VerticalAlign = LayoutAlignment.Start
            }
        );
        AlphaBarSelectorNode.AddEvent(AtkEventType.MouseDown, OnAlphaBarMouseDown);
    }

    public ImageNode AlphaBarBackgroundNode { get; }

    public ImageNode AlphaBarGradientNode { get; }

    public ImageNode AlphaBarSelectorNode { get; }

    public Action<float>? OnAlphaChanged { get; init; }

    public override Vector4 Color
    {
        get => AlphaBarGradientNode.Color;
        set
        {
            AlphaBarGradientNode.MultiplyColor = value.AsVector3();
            AlphaBarSelectorNode.Y             = Height - (Height * value.W) - 5.0f;
        }
    }

    public override ColorHelpers.HsvaColor ColorHsva
    {
        get => AlphaBarGradientNode.MultiplyColorHsva;
        set
        {
            AlphaBarGradientNode.MultiplyColorHsva = value with
            {
                A = 1.0f
            };
            AlphaBarSelectorNode.Y = Height - (Height * value.A) - 5.0f;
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
            alphaDragHandle?.Dispose();
            alphaDragHandle = null;
            base.Dispose(disposing, isNativeDestructor);
        }
    }

    private void OnAlphaBarMouseDown()
    {
        if (!isAlphaDragging)
        {
            alphaDragHandle = AtkEventManager.Instance().RegisterViewport
            (
                [AtkEventType.MouseMove, AtkEventType.MouseUp],
                AlphaSliderEvent,
                AlphaBarGradientNode
            );
            isAlphaDragging = true;
        }
    }

    private void AlphaSliderEvent(AtkEventArgs args)
    {
        switch (args.EventType)
        {
            case AtkEventType.MouseUp:
                alphaDragHandle?.Dispose();
                alphaDragHandle = null;
                isAlphaDragging = false;
                break;

            case AtkEventType.MouseMove:
            {
                var atkEventData  = args.EventData;
                var mousePosition = new Vector2(atkEventData->MouseData.PosX, atkEventData->MouseData.PosY);
                var scale = ParentAddon is not null ?
                                ParentAddon->Scale :
                                1.0f;
                var scaledHeight = AlphaBarGradientNode.Height * scale;
                var minY         = AlphaBarGradientNode.ScreenY;
                var maxY         = AlphaBarGradientNode.ScreenY + scaledHeight;

                if (mousePosition.Y >= minY &&
                    mousePosition.Y <= maxY)
                {
                    var alphaRatio = 1.0f - ((mousePosition.Y - AlphaBarGradientNode.ScreenY) / scaledHeight);

                    AlphaBarSelectorNode.Y = Height - (Height * alphaRatio) - 5.0f;
                    OnAlphaChanged?.Invoke(alphaRatio);
                }
                else if (mousePosition.Y < minY)
                {
                    AlphaBarSelectorNode.Y = -4.0f;
                    OnAlphaChanged?.Invoke(1.0f);
                }
                else if (mousePosition.Y > maxY)
                {
                    AlphaBarSelectorNode.Y = Height - 4.0f;
                    OnAlphaChanged?.Invoke(0.0f);
                }

                break;
            }
        }
    }
}
