using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Services;

/// <summary>
///     管理现有原生节点与界面的主题刷新，以及刷新后的通知。
/// </summary>
public static unsafe class AddonThemeManager
{
    /// <summary>
    ///     现有节点和界面完成主题刷新后触发。订阅者应在所属界面释放时取消订阅。
    /// </summary>
    public static event Action? ColorThemeChanged;

    /// <summary>
    ///     主题刷新修改文字绘制参数后触发，供宿主更新原生字体缓存。
    /// </summary>
    public static event Action<TextNode>? TextStyleChanged;

    /// <summary>
    ///     在游戏主线程上刷新现有节点和界面。调用前必须完成原生颜色表加载。
    /// </summary>
    public static void RefreshColorTheme()
    {
        foreach (var node in NodeBase.CreatedNodes.ToArray())
        {
            try
            {
                if (!node.NotifyColorThemeChanged())
                    continue;

                if (node is TextNode textNode &&
                    textNode.ConsumeTextStyleChanged())
                    TextStyleChanged?.Invoke(textNode);
            }
            catch (Exception ex)
            {
                DLog.Error($"刷新 {node.GetType().Name} 的颜色主题失败。", ex);
            }
        }

        foreach (var addon in NativeAddon.CreatedAddons.ToArray())
        {
            try
            {
                addon.NotifyColorThemeChanged();
            }
            catch (Exception ex)
            {
                DLog.Error($"刷新 {addon.GetType().Name} 的颜色主题失败。", ex);
            }
        }

        if (ColorThemeChanged == null)
            return;

        foreach (var handler in ColorThemeChanged.GetInvocationList())
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception ex)
            {
                DLog.Error("颜色主题变化回调失败。", ex);
            }
        }
    }

    internal static bool RefreshColor
    (
        ref ByteColor color,
        uint          colorID,
        ref ByteColor previous,
        bool          useThemeColor = true
    )
    {
        var next = AtkUIColorHolder.Instance()->GetColorUInt(colorID, useThemeColor);
        var updated = (color.RGBA & RGB_MASK) == (previous.RGBA & RGB_MASK) ?
                          (next   & RGB_MASK) | (color.RGBA     & ALPHA_MASK) :
                          color.RGBA;
        previous.RGBA = next;

        if (color.RGBA == updated)
            return false;

        color.RGBA = updated;
        return true;
    }

    #region 常量

    private const uint RGB_MASK   = 0x00FFFFFF;
    private const uint ALPHA_MASK = 0xFF000000;

    #endregion
}
