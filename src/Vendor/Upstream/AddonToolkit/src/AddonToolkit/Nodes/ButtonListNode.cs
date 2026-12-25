using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.Expansion.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkUnitBase = FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase;

namespace AddonToolkit.Nodes;

public unsafe class ButtonListNode<T> : CustomComponentNode
{
    private ButtonNode? selectedButtonNode;
    private bool        isFocusSet;

    public ButtonListNode()
    {
        BackgroundNode = new NineGridNode
        {
            NineGrid = ResolvedStyle.DropDown.PopupBackground
        };
        BackgroundNode.AttachNode(this);

        ScrollingListNode = new ScrollingNode
        {
            Padding     = new LayoutEdges(4.0f, 2.0f, 0.0f, 0.0f),
            ItemSpacing = 3.0f
        };
        ScrollingListNode.AttachNode(this);

        BuildTimelines();
    }

    public NineGridNode BackgroundNode { get; }

    public ScrollingNode ScrollingListNode { get; }

    public T? SelectedOption { get; set; }

    public List<T>? Options
    {
        get;
        set
        {
            field = value;
            RebuildNodeList();
        }
    }

    public Func<T, string>? LabelProvider { get; set; }

    public Action<T>? OnOptionSelected { get; set; }

    public int MaxButtons
    {
        get;
        set
        {
            field = value;
            RebuildNodeList();
        }
    } = 5;

    public bool AutoResizeHeight { get; set; }

    protected float ButtonNodeHeight { get; set; } = 22.0f;

    public void Show()
    {
        IsVisible = true;
        AddDrawFlags(DrawFlags.RenderOnTop);

        if (ParentAddon is not null)
            SetFocusable(ParentAddon);
    }

    public void Hide()
    {
        IsVisible = false;
        RemoveDrawFlags(DrawFlags.RenderOnTop);

        if (ParentAddon is not null)
            ClearFocusable(ParentAddon);
    }

    public void Toggle(bool newState)
    {
        if (newState)
            Show();
        else
            Hide();
    }

    public void SetFocusable(AtkUnitBase* addon)
    {
        foreach (ref var focusableNode in addon->AdditionalFocusableNodes)
        {
            if (focusableNode.Value is null)
            {
                focusableNode = ResNode;
                isFocusSet    = true;
            }
        }
    }

    public void ClearFocusable(AtkUnitBase* addon)
    {
        foreach (ref var focusableNode in addon->AdditionalFocusableNodes)
        {
            if (focusableNode.Value == ResNode)
            {
                focusableNode = null;
                isFocusSet    = false;
            }
        }
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        BackgroundNode.Size        = Size;
        ScrollingListNode.Size     = Vector2.Max(Vector2.Zero, new Vector2(Width - 8.0f, Height - 14.0f));
        ScrollingListNode.Position = new Vector2(2.0f, 4.0f);
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        BackgroundNode.NineGrid = style.DropDown.PopupBackground;
    }

    protected override void Dispose(bool disposing, bool isNativeDestructor)
    {
        if (!disposing)
            return;

        if (isFocusSet          &&
            !isNativeDestructor &&
            ParentAddon is not null)
            ClearFocusable(ParentAddon);

        base.Dispose(disposing, isNativeDestructor);
    }

    protected virtual string GetLabelForOption(T option) =>
        LabelProvider?.Invoke(option) ?? option?.ToString() ?? string.Empty;

    protected virtual void OnOptionClick(ButtonNode listButton, T option)
    {
        if (Options is null)
            return;

        selectedButtonNode?.Selected = false;
        selectedButtonNode           = listButton;
        selectedButtonNode.Selected  = true;

        SelectedOption = option;
        OnOptionSelected?.Invoke(SelectedOption);
    }

    private void RebuildNodeList()
    {
        using (ScrollingListNode.SuspendLayout())
        {
            ScrollingListNode.Clear();

            foreach (var option in Options ?? [])
            {
                var newButton = new ButtonNode
                {
                    ButtonStyle = ButtonStyle.ListItem,
                    Height      = ButtonNodeHeight,
                    String      = GetLabelForOption(option)
                };

                newButton.OnClick = () => OnOptionClick(newButton, option);
                ScrollingListNode.AddNode(newButton);
            }
        }

        if (AutoResizeHeight)
            Height = ScrollingListNode.Nodes.Sum(node => node.Height) + 24.0f;
    }

    private void BuildTimelines() =>
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 29)
                .AddLabel(1,  17, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(9,  0,  AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(10, 18, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(19, 0,  AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(20, 7,  AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(29, 0,  AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build()
        );
}
