using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Presets;

public static class NodePresets
{
    public static NineGridNode CreateBorderNineGrid() =>
        new()
        {
            TexturePath        = PARTY_BORDER_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(64.0f, 64.0f),
            Offsets            = new Vector4(20.0f),
            PartsRenderType    = 108
        };

    public static NineGridNode CreateBackground(BackgroundType type = BackgroundType.GoldFrame)
    {
        var node = new NineGridNode();
        ApplyBackground(node, type);
        return node;
    }

    public static void ApplyBackground(NineGridNode node, BackgroundType type) =>
        node.NineGrid = UIStyles.Standard.GetBackgroundSpec(type);

    public static ImageNode CreateInfoMarker() =>
        new()
        {
            TexturePath        = CIRCLE_BUTTONS_HR_TEXTURE,
            TextureCoordinates = new Vector2(112.0f, 84.0f),
            TextureSize        = new Vector2(28.0f),
            WrapMode           = WrapMode.Stretch,
            Size               = new Vector2(28.0f)
        };

    public static ImageNode CreateAlphaBackground() =>
        new()
        {
            TexturePath = AddonToolkitLibrary.GetAssetPath(ALPHA_BACKGROUND_ASSET),
            WrapMode    = WrapMode.Tile
        };

    public static void ApplyCircleIcon(ImageNode node, CircleButtonIcon icon)
    {
        var region = GetCircleIconRegion(icon);
        node.TexturePath        = CIRCLE_BUTTONS_TEXTURE;
        node.TextureCoordinates = new Vector2(region.X, region.Y);
        node.TextureSize        = new Vector2(region.Z, region.W);
        node.WrapMode           = WrapMode.Stretch;
        node.ImageNodeFlags &= ~(ImageNodeFlags.AutoFit |
                                 ImageNodeFlags.FlipH);

        if (icon == CircleButtonIcon.RightArrow)
            node.ImageNodeFlags |= ImageNodeFlags.FlipH;
    }

    public static void ApplyCameraSettingsIcon(ImageNode node, CameraSettingsButtonIcon icon)
    {
        var region = GetCameraSettingsIconRegion(icon);
        node.TexturePath        =  CAMERA_SETTINGS_TEXTURE;
        node.TextureCoordinates =  new Vector2(region.X, region.Y);
        node.TextureSize        =  new Vector2(region.Z, region.W);
        node.WrapMode           =  WrapMode.Stretch;
        node.ImageNodeFlags     &= ~ImageNodeFlags.AutoFit;
    }

    public static void ApplyCraftGauge(GaugeBarNode node, CraftGaugeType type)
    {
        node.TexturePath = SYNTHESIS_TEXTURE;
        node.FillV = type == CraftGaugeType.Quality ?
                         48.0f :
                         60.0f;
    }

    public static LayerLayoutNode CreateBackgroundText
    (
        ReadOnlySeString text,
        out TextNode     textNode,
        out NineGridNode backgroundNode
    )
    {
        var container = new LayerLayoutNode
        {
            Padding = LayoutEdges.Horizontal(10.0f, 10.0f)
        };
        using var scope = container.SuspendLayout();

        backgroundNode = new NineGridNode
        {
            TexturePath        = TOOLTIP_S_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(32.0f, 24.0f),
            TopOffset          = 10.0f,
            BottomOffset       = 10.0f,
            LeftOffset         = 15.0f,
            RightOffset        = 15.0f
        };
        container.BackgroundNode = backgroundNode;

        textNode = new TextNode
        {
            AlignmentType      = AlignmentType.Center,
            TextFlags          = TextFlags.Edge,
            TextOutlineColorID = 55,
            FontSize           = 23,
            FontType           = FontType.TrumpGothic,
            String             = text
        };
        container.AddNode(textNode);

        return container;
    }

    private static Vector4 GetCircleIconRegion(CircleButtonIcon icon) =>
        icon switch
        {
            CircleButtonIcon.Gear                                     => new Vector4(0.0f,   0.0f,   28.0f, 28.0f),
            CircleButtonIcon.Filter                                   => new Vector4(28.0f,  0.0f,   28.0f, 28.0f),
            CircleButtonIcon.Sort                                     => new Vector4(56.0f,  0.0f,   28.0f, 28.0f),
            CircleButtonIcon.QuestionMark                             => new Vector4(84.0f,  0.0f,   28.0f, 28.0f),
            CircleButtonIcon.Refresh                                  => new Vector4(112.0f, 0.0f,   28.0f, 28.0f),
            CircleButtonIcon.ChatBubble                               => new Vector4(140.0f, 0.0f,   28.0f, 28.0f),
            CircleButtonIcon.LeftArrow or CircleButtonIcon.RightArrow => new Vector4(168.0f, 0.0f,   28.0f, 28.0f),
            CircleButtonIcon.UpArrow                                  => new Vector4(196.0f, 0.0f,   28.0f, 28.0f),
            CircleButtonIcon.Chest                                    => new Vector4(224.0f, 0.0f,   28.0f, 28.0f),
            CircleButtonIcon.Document                                 => new Vector4(0.0f,   28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Edit                                     => new Vector4(28.0f,  28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Add                                      => new Vector4(56.0f,  28.0f,  28.0f, 28.0f),
            CircleButtonIcon.RightArrowSmall                          => new Vector4(84.0f,  28.0f,  28.0f, 28.0f),
            CircleButtonIcon.MusicNote                                => new Vector4(112.0f, 28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Sprout                                   => new Vector4(140.0f, 28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Dice                                     => new Vector4(168.0f, 28.0f,  28.0f, 28.0f),
            CircleButtonIcon.DownArrow                                => new Vector4(196.0f, 28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Text                                     => new Vector4(224.0f, 28.0f,  28.0f, 28.0f),
            CircleButtonIcon.Eye                                      => new Vector4(0.0f,   56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Envelope                                 => new Vector4(28.0f,  56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Volume                                   => new Vector4(56.0f,  56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Mute                                     => new Vector4(84.0f,  56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Waveform                                 => new Vector4(112.0f, 56.0f,  28.0f, 28.0f),
            CircleButtonIcon.CheckedBox                               => new Vector4(140.0f, 56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Cross                                    => new Vector4(168.0f, 56.0f,  28.0f, 28.0f),
            CircleButtonIcon.Globe                                    => new Vector4(196.0f, 56.0f,  28.0f, 28.0f),
            CircleButtonIcon.GoldGear                                 => new Vector4(0.0f,   84.0f,  28.0f, 28.0f),
            CircleButtonIcon.GoldFilter                               => new Vector4(28.0f,  84.0f,  28.0f, 28.0f),
            CircleButtonIcon.Reset                                    => new Vector4(56.0f,  84.0f,  28.0f, 28.0f),
            CircleButtonIcon.GoldRing                                 => new Vector4(84.0f,  84.0f,  28.0f, 28.0f),
            CircleButtonIcon.ExclamationMark                          => new Vector4(112.0f, 84.0f,  28.0f, 28.0f),
            CircleButtonIcon.GoldDocument                             => new Vector4(140.0f, 84.0f,  28.0f, 28.0f),
            CircleButtonIcon.ChatSettings                             => new Vector4(168.0f, 84.0f,  28.0f, 28.0f),
            CircleButtonIcon.DeliveryCart                             => new Vector4(196.0f, 84.0f,  28.0f, 28.0f),
            CircleButtonIcon.MagnifyingGlass                          => new Vector4(0.0f,   112.0f, 24.0f, 24.0f),
            CircleButtonIcon.EditSmall                                => new Vector4(24.0f,  112.0f, 24.0f, 24.0f),
            CircleButtonIcon.Hat                                      => new Vector4(48.0f,  112.0f, 24.0f, 24.0f),
            CircleButtonIcon.Helmet                                   => new Vector4(72.0f,  112.0f, 24.0f, 24.0f),
            CircleButtonIcon.Sword                                    => new Vector4(96.0f,  112.0f, 24.0f, 24.0f),
            CircleButtonIcon.Face                                     => new Vector4(120.0f, 112.0f, 24.0f, 24.0f),
            CircleButtonIcon.PersonStanding                           => new Vector4(144.0f, 112.0f, 24.0f, 24.0f),
            CircleButtonIcon.PaintBucket                              => new Vector4(0.0f,   136.0f, 24.0f, 24.0f),
            CircleButtonIcon.EyeSmall                                 => new Vector4(24.0f,  136.0f, 24.0f, 24.0f),
            CircleButtonIcon.Undo                                     => new Vector4(48.0f,  136.0f, 24.0f, 24.0f),
            CircleButtonIcon.PinnedDocument                           => new Vector4(72.0f,  136.0f, 24.0f, 24.0f),
            CircleButtonIcon.CrossSmall                               => new Vector4(96.0f,  136.0f, 24.0f, 24.0f),
            _                                                         => throw new ArgumentOutOfRangeException(nameof(icon), icon, null)
        };

    private static Vector4 GetCameraSettingsIconRegion(CameraSettingsButtonIcon icon) =>
        icon switch
        {
            CameraSettingsButtonIcon.EyeWithRays         => new Vector4(0.0f,   0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.LightWithRays       => new Vector4(36.0f,  0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.PersonLookingBack   => new Vector4(72.0f,  0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.PersonRaisingArms   => new Vector4(108.0f, 0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.GoldFrame           => new Vector4(144.0f, 0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.SilverFrame         => new Vector4(180.0f, 0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.PersonStanding      => new Vector4(216.0f, 0.0f,   36.0f, 36.0f),
            CameraSettingsButtonIcon.PortraitFrame       => new Vector4(252.0f, 0.0f,   18.0f, 26.0f),
            CameraSettingsButtonIcon.ActivePortraitFrame => new Vector4(270.0f, 0.0f,   18.0f, 26.0f),
            CameraSettingsButtonIcon.GoldSquare          => new Vector4(252.0f, 26.0f,  14.0f, 14.0f),
            CameraSettingsButtonIcon.Pause               => new Vector4(0.0f,   36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.FastForward         => new Vector4(36.0f,  36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.ResetCamera         => new Vector4(72.0f,  36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.ResetPosition       => new Vector4(108.0f, 36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.PauseAll            => new Vector4(144.0f, 36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.PlayAll             => new Vector4(180.0f, 36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.Gradient            => new Vector4(216.0f, 36.0f,  36.0f, 36.0f),
            CameraSettingsButtonIcon.Move                => new Vector4(100.0f, 72.0f,  24.0f, 24.0f),
            CameraSettingsButtonIcon.VerticalSeparator   => new Vector4(124.0f, 72.0f,  8.0f,  24.0f),
            CameraSettingsButtonIcon.FastForwardSmall    => new Vector4(132.0f, 72.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.FilterSmall         => new Vector4(150.0f, 72.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.ColorSwatch         => new Vector4(240.0f, 72.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.RedLight            => new Vector4(41.0f,  73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.GreenLight          => new Vector4(61.0f,  73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.BlueLight           => new Vector4(81.0f,  73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.RotateSmall         => new Vector4(168.0f, 73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.LightSmall          => new Vector4(186.0f, 73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.LightingSmall       => new Vector4(204.0f, 73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.FunnelSmall         => new Vector4(222.0f, 73.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.MoveSmall           => new Vector4(1.0f,   74.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.ZoomSmall           => new Vector4(21.0f,  74.0f,  18.0f, 18.0f),
            CameraSettingsButtonIcon.CameraSettings      => new Vector4(0.0f,   96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.ScreenEffect        => new Vector4(48.0f,  96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.LightingSettings    => new Vector4(96.0f,  96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.MotionSettings      => new Vector4(144.0f, 96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.PoseSettings        => new Vector4(192.0f, 96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.AdvancedSettings    => new Vector4(240.0f, 96.0f,  48.0f, 40.0f),
            CameraSettingsButtonIcon.Light1              => new Vector4(0.0f,   136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Light2              => new Vector4(36.0f,  136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Light3              => new Vector4(72.0f,  136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Light               => new Vector4(108.0f, 136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.ResetLighting       => new Vector4(144.0f, 136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Reset               => new Vector4(180.0f, 136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.TiltHead            => new Vector4(216.0f, 136.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.LockTime            => new Vector4(0.0f,   172.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.FaceLight           => new Vector4(36.0f,  172.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.CharacterMotion     => new Vector4(72.0f,  172.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.CharacterGroup      => new Vector4(108.0f, 172.0f, 48.0f, 40.0f),
            CameraSettingsButtonIcon.TargetMarker        => new Vector4(156.0f, 172.0f, 40.0f, 24.0f),
            CameraSettingsButtonIcon.ResetGaze           => new Vector4(204.0f, 176.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.ResetExpression     => new Vector4(240.0f, 176.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.RightArrowSmall     => new Vector4(156.0f, 196.0f, 16.0f, 16.0f),
            CameraSettingsButtonIcon.Edit                => new Vector4(0.0f,   208.0f, 48.0f, 40.0f),
            CameraSettingsButtonIcon.Guide               => new Vector4(48.0f,  208.0f, 48.0f, 40.0f),
            CameraSettingsButtonIcon.Light1Marker        => new Vector4(96.0f,  212.0f, 24.0f, 36.0f),
            CameraSettingsButtonIcon.Light2Marker        => new Vector4(120.0f, 212.0f, 24.0f, 36.0f),
            CameraSettingsButtonIcon.Light3Marker        => new Vector4(144.0f, 212.0f, 24.0f, 36.0f),
            CameraSettingsButtonIcon.Eye                 => new Vector4(168.0f, 212.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Repeat              => new Vector4(204.0f, 212.0f, 36.0f, 36.0f),
            CameraSettingsButtonIcon.Play                => new Vector4(240.0f, 212.0f, 36.0f, 36.0f),
            _                                            => throw new ArgumentOutOfRangeException(nameof(icon), icon, null)
        };

    #region 常量

    private const string PARTY_BORDER_TEXTURE      = "ui/uld/PartyListTargetBase.tex";
    private const string CIRCLE_BUTTONS_TEXTURE    = "ui/uld/CircleButtons.tex";
    private const string CIRCLE_BUTTONS_HR_TEXTURE = "ui/uld/img04/CircleButtons_hr1.tex";
    private const string CAMERA_SETTINGS_TEXTURE   = "ui/uld/CameraSettings.tex";
    private const string SYNTHESIS_TEXTURE         = "ui/uld/Synthesis.tex";
    private const string TOOLTIP_S_TEXTURE         = "ui/uld/ToolTipS.tex";
    private const string ALPHA_BACKGROUND_ASSET    = "alpha_background.webp";

    #endregion
}
