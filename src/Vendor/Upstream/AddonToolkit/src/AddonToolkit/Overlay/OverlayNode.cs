using System.Numerics;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Overlay;

/// <summary>
///     用于在 <see cref="OverlayScope" /> 托管的覆盖层界面中显示的节点基类。
///     可直接实例化承载子节点并订阅 <see cref="Updating" />，也可继承并重写 <see cref="OnUpdate" />。
/// </summary>
public unsafe class OverlayNode : ResNode
{
    private float globalScale = 1.0f;

    internal bool IsRegisteredInOverlay { get; set; }

    /// <summary>
    ///     构造覆盖层节点，默认在首次更新前隐藏原生节点以避免未定位时在左上角闪烁。
    /// </summary>
    public OverlayNode() => base.IsVisible = false;

    /// <summary>
    ///     获取该节点挂载的目标覆盖层深度层级，默认为 <see cref="OverlayLayer.Foreground" />。
    /// </summary>
    public virtual OverlayLayer Layer { get; init; } = OverlayLayer.Foreground;

    /// <summary>
    ///     获取或设置该节点在游戏原生界面状态变化时的自动隐藏策略，默认为 <see cref="OverlayVisibility.Default" />。
    /// </summary>
    public virtual OverlayVisibility Visibility { get; set; } = OverlayVisibility.Default;

    /// <summary>
    ///     获取或设置该节点是否跟随游戏的全局界面缩放倍率。
    ///     启用后节点及其子节点的显示倍率会乘以全局界面倍率，节点位置仍使用屏幕像素坐标；默认关闭。
    /// </summary>
    public virtual bool UseGlobalScale
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            UpdateGlobalScale();
        }
    }

    /// <summary>
    ///     获取或设置节点在水平方向的局部缩放倍率，不包含自动应用的全局界面倍率。
    /// </summary>
    public override float ScaleX
    {
        get => base.ScaleX / globalScale;
        set => base.ScaleX = value * globalScale;
    }

    /// <summary>
    ///     获取或设置节点在垂直方向的局部缩放倍率，不包含自动应用的全局界面倍率。
    /// </summary>
    public override float ScaleY
    {
        get => base.ScaleY / globalScale;
        set => base.ScaleY = value * globalScale;
    }

    /// <summary>
    ///     获取或设置节点的局部缩放倍率，不包含自动应用的全局界面倍率。
    ///     启用 <see cref="UseGlobalScale" /> 时，实际显示倍率为此值与全局界面倍率的乘积。
    /// </summary>
    public override Vector2 Scale
    {
        get => base.Scale / globalScale;
        set => base.Scale = value * globalScale;
    }

    /// <summary>
    ///     获取或设置该节点的期望可见性状态，最终可见性会在每帧更新时结合 <see cref="Visibility" /> 策略计算。
    /// </summary>
    public override bool IsVisible { get; set; } = true;

    /// <summary>
    ///     每帧在 <see cref="OnUpdate" /> 之后触发的更新事件，适合无需派生子类时的轻量更新逻辑。
    /// </summary>
    public event Action<OverlayNode>? Updating;

    /// <summary>
    ///     以节点当前尺寸的中心对齐到指定的屏幕像素坐标。
    /// </summary>
    /// <param name="screenPosition">目标屏幕像素坐标。</param>
    public void CenterAt
    (
        Vector2 screenPosition
    ) => Position = screenPosition - (Size * 0.5f);

    /// <summary>
    ///     触发 <see cref="OnUpdate" /> 与 <see cref="Updating" />，并根据当前原生界面状态同步最终可见性。
    /// </summary>
    public void Update() => Update(OverlayHost.QueryHiddenMask());

    internal void Update
    (
        OverlayVisibility hiddenMask
    )
    {
        OnUpdate();
        if (IsDisposed)
            return;

        Updating?.Invoke(this);
        if (IsDisposed)
            return;

        base.IsVisible = IsVisible && (Visibility & hiddenMask) == OverlayVisibility.Always;
    }

    /// <summary>
    ///     每帧在覆盖层界面更新时执行的派生类更新逻辑。
    /// </summary>
    protected virtual void OnUpdate()
    {
    }

    internal void UpdateGlobalScale()
    {
        var newGlobalScale = UseGlobalScale ?
                                 AtkUnitBase.GetGlobalUIScale() :
                                 1.0f;
        if (newGlobalScale.Equals(globalScale))
            return;

        var scale = base.Scale / globalScale * newGlobalScale;
        globalScale = newGlobalScale;
        ResNode->SetScale(scale.X, scale.Y);
    }
}
