using System.Numerics;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;

namespace AddonToolkit.Presets;

/// <summary>基于热键栏原生锁图标封装的锁定切换复选框节点，内置开锁、按下与闭锁三态贴图及交互时间轴。</summary>
public sealed class LockToggleNode : CheckboxNode
{
    /// <summary>构造一个原生热键栏锁图标切换节点。</summary>
    public LockToggleNode()
    {
        Size                    = DEFAULT_SIZE;
        BoxBackground.IsVisible = false;
        BoxForeground.IsVisible = false;
        Label.IsVisible         = false;

        IconNode = new ImageNode
        {
            Size = DEFAULT_SIZE
        };
        IconNode.TryLoadULDPartList(ACTION_BAR_ULD, LOCK_ICON_PART_LIST_ID);
        IconNode.AttachNode(this);
        IconNode.AddTimeline(CreateIconTimeline());
    }

    /// <summary>承载开锁/按下/闭锁三态贴图的图标节点。</summary>
    public ImageNode IconNode { get; }

    /// <summary>静默更新锁定勾选状态而不触发 <see cref="CheckboxNode.OnClick" /> 回调。</summary>
    public void SetCheckedSilently(bool isChecked)
    {
        if (IsChecked == isChecked)
            return;

        var handler = OnClick;
        OnClick = null;

        try
        {
            IsChecked = isChecked;
        }
        finally
        {
            OnClick = handler;
        }
    }

    private static Timeline CreateIconTimeline() =>
        new TimelineBuilder()
            .BeginFrameSet(1, 10)
            .AddFrame(1, addColor: Vector3.Zero, multiplyColor: new Vector3(100.0f))
            .AddFrame(1, partID: 1)
            .EndFrameSet()
            .BeginFrameSet(11, 20)
            .AddFrame(11, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(13, addColor: new Vector3(40.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(11, partID: 1)
            .AddFrame(13, partID: 1)
            .EndFrameSet()
            .BeginFrameSet(21, 30)
            .AddFrame(21, addColor: new Vector3(60.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(21, partID: 2)
            .EndFrameSet()
            .BeginFrameSet(31, 40)
            .AddFrame(31, addColor: Vector3.Zero, multiplyColor: new Vector3(50.0f))
            .AddFrame(31, partID: 1)
            .EndFrameSet()
            .BeginFrameSet(41, 50)
            .AddFrame(41, addColor: new Vector3(60.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(43, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(41, partID: 1)
            .AddFrame(43, partID: 1)
            .EndFrameSet()
            .BeginFrameSet(51, 60)
            .AddFrame(51, addColor: new Vector3(40.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(53, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(51, partID: 1)
            .AddFrame(53, partID: 1)
            .EndFrameSet()
            .BeginFrameSet(61, 70)
            .AddFrame(61, addColor: Vector3.Zero, multiplyColor: new Vector3(100.0f))
            .AddFrame(61, partID: 3)
            .EndFrameSet()
            .BeginFrameSet(71, 80)
            .AddFrame(71, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(73, addColor: new Vector3(40.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(71, partID: 3)
            .AddFrame(73, partID: 3)
            .EndFrameSet()
            .BeginFrameSet(81, 90)
            .AddFrame(81, addColor: new Vector3(60.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(81, partID: 2)
            .EndFrameSet()
            .BeginFrameSet(91, 100)
            .AddFrame(91, addColor: Vector3.Zero, multiplyColor: new Vector3(50.0f))
            .AddFrame(91, partID: 3)
            .EndFrameSet()
            .BeginFrameSet(101, 110)
            .AddFrame(101, addColor: new Vector3(60.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(103, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(101, partID: 3)
            .AddFrame(103, partID: 3)
            .EndFrameSet()
            .BeginFrameSet(111, 120)
            .AddFrame(111, addColor: new Vector3(40.0f), multiplyColor: new Vector3(100.0f))
            .AddFrame(113, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
            .AddFrame(111, partID: 3)
            .AddFrame(113, partID: 3)
            .EndFrameSet()
            .Build();

    #region 常量

    private const string ACTION_BAR_ULD         = "ui/uld/ActionBar.uld";
    private const uint   LOCK_ICON_PART_LIST_ID = 6;

    private static readonly Vector2 DEFAULT_SIZE = new(20.0f, 24.0f);

    #endregion
}
