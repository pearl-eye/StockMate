using AddonToolkit.Styles.Beastmaster;
using AddonToolkit.Styles.BlueMage;
using AddonToolkit.Styles.CosmicExploration;
using AddonToolkit.Styles.Island;
using AddonToolkit.Styles.Lobby;
using AddonToolkit.Styles.OccultCrescent;
using AddonToolkit.Styles.Standard;

namespace AddonToolkit.Styles;

/// <summary>提供 AddonToolkit 内置界面风格的单例入口。</summary>
public static class UIStyles
{
    /// <summary>游戏标准系统风格（随全局主题自动联动）。</summary>
    public static StandardUIStyle Standard { get; } = new();

    /// <summary>无人岛（MJI）木纹风格。</summary>
    public static IslandUIStyle Island { get; } = new();

    /// <summary>新月岛（MKD）星空风格。</summary>
    public static OccultCrescentUIStyle OccultCrescent { get; } = new();

    /// <summary>驯兽师图鉴（XBM Note）风格。</summary>
    public static BeastmasterNoteUIStyle BeastmasterNote { get; } = new();

    /// <summary>驯兽师商店（XBM Shop）风格。</summary>
    public static BeastmasterShopUIStyle BeastmasterShop { get; } = new();

    /// <summary>宇宙探索（WKS）科幻风格。</summary>
    public static CosmicExplorationUIStyle CosmicExploration { get; } = new();

    /// <summary>青魔法书（Aoz）典籍风格。</summary>
    public static BlueMageUIStyle BlueMage { get; } = new();

    /// <summary>登录大厅（CharaMake / CharaSelect）蓝光弹窗风格。</summary>
    public static LobbyUIStyle Lobby { get; } = new();

    /// <summary>登录大厅（CharaMakeBg）无边框渐隐浮层风格。</summary>
    public static LobbyOverlayUIStyle LobbyOverlay { get; } = new();
}
