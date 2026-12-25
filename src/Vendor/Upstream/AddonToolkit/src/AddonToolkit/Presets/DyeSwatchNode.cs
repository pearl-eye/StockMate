using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace AddonToolkit.Presets;

public sealed class DyeSwatchNode : LayerLayoutNode
{
    private readonly ImageNode fillNode;
    private readonly ImageNode metallicNode;
    private readonly ImageNode frameNode;
    private readonly ImageNode selectedNode;
    private readonly bool      isCircle;

    public DyeSwatchNode(bool isCircle = false)
    {
        this.isCircle = isCircle;

        fillNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        fillNode.TryLoadULDPart
        (
            TEXTURE_ULD,
            COLOR_PART_LIST,
            isCircle ?
                0u :
                3u
        );

        metallicNode = new ImageNode
        {
            TexturePath        = TEXTURE_PATH,
            TextureCoordinates = new Vector2(48.0f, 88.0f),
            TextureSize        = new Vector2(40.0f, 40.0f),
            WrapMode           = WrapMode.Stretch,
            Alpha              = METALLIC_ALPHA,
            IsVisible          = false
        };

        frameNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        frameNode.TryLoadULDPart
        (
            TEXTURE_ULD,
            COLOR_PART_LIST,
            isCircle ?
                1u :
                4u
        );

        selectedNode = new ImageNode
        {
            WrapMode  = WrapMode.Stretch,
            IsVisible = false
        };

        if (isCircle)
            selectedNode.TryLoadULDPart(TEXTURE_ULD, COLOR_PART_LIST, 2);
        else
        {
            selectedNode.TexturePath        = TEXTURE_PATH;
            selectedNode.TextureCoordinates = new Vector2(80.0f, 48.0f);
            selectedNode.TextureSize        = new Vector2(40.0f, 40.0f);
        }

        AddNodes([fillNode, metallicNode, frameNode, selectedNode]);
    }

    public Vector4 SwatchColor
    {
        get => fillNode.Color;
        set => fillNode.Color = value;
    }

    public bool IsMetallic
    {
        get => metallicNode.IsVisible;
        set => metallicNode.IsVisible = value;
    }

    public bool IsSelected
    {
        get => selectedNode.IsVisible;
        set => selectedNode.IsVisible = value;
    }

    public bool IsRainbow
    {
        get;
        set
        {
            field = value;

            if (value)
            {
                fillNode.TexturePath        = TEXTURE_PATH;
                fillNode.TextureCoordinates = new Vector2(0.0f,  88.0f);
                fillNode.TextureSize        = new Vector2(48.0f, 48.0f);
                fillNode.Color              = Vector4.One;
            }
            else
            {
                fillNode.TryLoadULDPart
                (
                    TEXTURE_ULD,
                    COLOR_PART_LIST,
                    isCircle ?
                        0u :
                        3u
                );
            }
        }
    }

    public void SetStain(Stain stain)
    {
        IsRainbow   = false;
        SwatchColor = stain.Color.ReverseToVector4();
        IsMetallic  = stain.IsMetallic;
    }

    public bool SetStain(uint stainID)
    {
        if (!IDataManager.Instance().GetExcelSheet<Stain>().TryGetRow(stainID, out var stain))
            return false;

        SetStain(stain);
        return true;
    }

    #region 常量

    private const string TEXTURE_PATH    = "ui/uld/ListColorChooser.tex";
    private const string TEXTURE_ULD     = "ui/uld/ListColorChooser.uld";
    private const uint   COLOR_PART_LIST = 8;
    private const float  METALLIC_ALPHA  = 0.72f;

    #endregion
}
