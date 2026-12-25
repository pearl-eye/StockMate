using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Nodes;

namespace AddonToolkit.Styles.Lobby.Components;

/// <summary>登录大厅（CharaMake / CharaSelect / ConfigBackUp）专属功能图标节点。</summary>
public sealed class LobbyIconNode : ImageNode
{
    private LobbyIcon icon;

    /// <summary>构造登录大厅专属图标节点并应用指定图标切片。</summary>
    public LobbyIconNode(LobbyIcon icon = LobbyIcon.DiamondMarker)
    {
        this.icon = icon;
        ApplyIcon(icon);
        Size = TextureSize;
    }

    /// <summary>获取或设置当前显示的登录大厅图标类型。</summary>
    public LobbyIcon Icon
    {
        get => icon;
        set
        {
            if (icon == value)
                return;

            var previousSize = TextureSize;
            icon = value;
            ApplyIcon(value);

            if (Size == previousSize)
                Size = TextureSize;
        }
    }

    /// <summary>节点期望尺寸，默认与当前图标切片尺寸一致。</summary>
    public override Vector2 PreferredSize =>
        TextureSize != Vector2.Zero ?
            TextureSize :
            new Vector2(24.0f, 24.0f);

    private void ApplyIcon(LobbyIcon targetIcon) =>
        Texture = GetSlice(targetIcon);

    private static TextureSlice GetSlice(LobbyIcon targetIcon) =>
        targetIcon switch
        {
            LobbyIcon.LeftArrowLarge  => new TextureSlice(CHARA_MAKE_TEXTURE,   new Vector2(320.0f, 0.0f),   new Vector2(56.0f, 56.0f)),
            LobbyIcon.RightArrowLarge => new TextureSlice(CHARA_MAKE_TEXTURE,   new Vector2(320.0f, 56.0f),  new Vector2(56.0f, 56.0f)),
            LobbyIcon.Return          => new TextureSlice(CHARA_SELECT_TEXTURE, new Vector2(0.0f,   88.0f),  new Vector2(48.0f, 48.0f)),
            LobbyIcon.DiamondMarker   => new TextureSlice(CHARA_SELECT_TEXTURE, new Vector2(364.0f, 88.0f),  new Vector2(24.0f, 24.0f)),
            LobbyIcon.Warning         => new TextureSlice(CHARA_SELECT_TEXTURE, new Vector2(406.0f, 90.0f),  new Vector2(46.0f, 46.0f)),
            LobbyIcon.RandomDice      => new TextureSlice(CHARA_MAKE_TEXTURE,   new Vector2(372.0f, 288.0f), new Vector2(44.0f, 44.0f)),
            LobbyIcon.ServerStatus    => new TextureSlice(CHARA_MAKE_TEXTURE,   new Vector2(384.0f, 168.0f), new Vector2(20.0f, 28.0f)),
            LobbyIcon.BackupGear      => new TextureSlice(BACKUP_TEXTURE,       new Vector2(0.0f,   252.0f), new Vector2(24.0f, 24.0f)),
            LobbyIcon.BackupFrame     => new TextureSlice(BACKUP_TEXTURE,       Vector2.Zero,                new Vector2(36.0f, 36.0f)),
            LobbyIcon.DataImport      => new TextureSlice(DATA_IMPORT_TEXTURE,  Vector2.Zero,                new Vector2(24.0f, 24.0f)),
            _                         => throw new ArgumentOutOfRangeException(nameof(targetIcon), targetIcon, null)
        };

    #region 常量

    private const string CHARA_MAKE_TEXTURE   = "ui/uld/CharaMake.tex";
    private const string CHARA_SELECT_TEXTURE = "ui/uld/CharaSelect.tex";
    private const string BACKUP_TEXTURE       = "ui/uld/ConfigBackUp.tex";
    private const string DATA_IMPORT_TEXTURE  = "ui/uld/CharaMake_DataImport.tex";

    #endregion
}
