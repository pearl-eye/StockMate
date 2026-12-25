using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Parts;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

/// <summary>
///     Implementation of the games NumericInputNode and associated component.
/// </summary>
public unsafe class NumericInputNode : ComponentNode<AtkComponentNumericInput, AtkUldComponentDataNumericInput>
{
    private AllowedEntities previousInputSanitizationFlags;
    private bool            isInputSanitizationFlagsOverridden;
    private string?         pendingInputText;
    private int             pendingPreviousValue;
    private ByteColor       previousFocusColor;
    private ByteColor       previousDefaultColor;

    /// <summary>
    ///     Constructs a new <see cref="NumericInputNode" />.
    /// </summary>
    public NumericInputNode()
    {
        SetInternalComponentType(ComponentType.NumericInput);

        BackgroundNode = new NineGridNode
        {
            NodeID   = 8,
            Position = Vector2.Zero,
            Height   = 24.0f
        };
        BackgroundNode.AttachNode(this);

        AddButton = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            NodeID      = 7,
            Size        = new Vector2(28.0f, 28.0f)
        };
        AddButton.AttachNode(this);

        SubtractButton = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            NodeID      = 6,
            Size        = new Vector2(28.0f, 28.0f)
        };
        SubtractButton.AttachNode(this);

        ValueTextNode = new TextNode
        {
            NodeID        = 5,
            Position      = new Vector2(6.0f, 6.0f),
            AlignmentType = AlignmentType.Center,
            Role          = UITextRole.Input,
            String        = "999"
        };
        ValueTextNode.AttachNode(this);

        FocusBorderNode = new NineGridNode
        {
            NodeID    = 4,
            Position  = new Vector2(-3.0f, -2.0f),
            IsVisible = false
        };
        FocusBorderNode.AttachNode(this);

        CursorNode = new CursorNode
        {
            NodeID  = 2,
            Size    = new Vector2(4.0f, 24.0f),
            OriginY = 4.0f
        };

        CursorNode.AttachNode(this);

        ApplyStyle(ResolvedStyle);

        BuildTimelines();

        Data->Nodes[0] = ValueTextNode.NodeID;
        Data->Nodes[1] = 0;
        Data->Nodes[2] = CursorNode.NodeID;
        Data->Nodes[3] = AddButton.NodeID;
        Data->Nodes[4] = SubtractButton.NodeID;

        Data->Max        = int.MaxValue;
        Data->FocusColor = AtkUIColorHolder.Instance()->GetColorByte(ResolvedStyle.NumericInput.FocusColorID, ResolvedStyle.UseThemeColor);

        InitializeComponentEvents();
        previousFocusColor   = Component->FocusColor;
        previousDefaultColor = Component->DefaultTextColor;

        AddEvent(AtkEventType.ValueUpdate, ValueUpdateHandler);
    }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public ButtonBase AddButton { get; }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public NineGridNode BackgroundNode { get; }

    public ResNode CursorNode { get; }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public NineGridNode FocusBorderNode { get; }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public ButtonBase SubtractButton { get; }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public TextNode ValueTextNode { get; }

    /// <summary>
    ///     Gets or sets the current value of the input.
    /// </summary>
    /// <remarks>
    ///     Setting the value this way will still trigger <see cref="OnValueUpdate" />, but will not trigger any sound effects.
    /// </remarks>
    public int Value
    {
        get => Component->Value;
        set => Component->InnerSetValue(value, true, false);
    }

    /// <summary>
    ///     设置数值并保留原生数字格式，不触发数值变化回调或提示音。
    /// </summary>
    /// <param name="value">由原生组件按当前范围钳制的目标数值。</param>
    public void SetValueSilent(int value)
        => Component->InnerSetValue(value, false, false);

    /// <summary>
    ///     Gets or sets the minimum value allowed.
    /// </summary>
    public int Min
    {
        get => Component->Data.Min;
        set => Component->Data.Min = value;
    }

    /// <summary>
    ///     Gets or sets the maximum value allowed.
    /// </summary>
    public int Max
    {
        get => Component->Data.Max;
        set => Component->Data.Max = value;
    }

    /// <summary>
    ///     Gets or sets the range of values allowed.
    /// </summary>
    public Range Range
    {
        get => new(Min, Max);
        set
        {
            Min = value.Start.Value;
            Max = value.End.Value;
        }
    }

    /// <summary>
    ///     Gets or sets how much the value will be increased for each scroll or button press.
    /// </summary>
    public int Step
    {
        get => Component->Data.Add;
        set => Component->Data.Add = value;
    }

    /// <summary>
    ///     Gets or sets the action that is invoked when the value changes. Contains the new value.
    /// </summary>
    public Action<int>? OnValueUpdate { get; set; }

    /// <summary>
    ///     按下回车键提交输入时触发的回调，参数为当前数值。
    /// </summary>
    public Action<int>? OnInputComplete { get; set; }

    public override Vector2 PreferredSize => new(120.0f, 24.0f);

    public override Vector2 MinimumSize => new(64.0f, 20.0f);

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        ValueTextNode.Size     = new Vector2(MathF.Max(0.0f, Width - 58.0f), MathF.Max(0.0f, Height * 0.5f));
        ValueTextNode.Position = new Vector2(6.0f,                           ((Height - ValueTextNode.Height) * 0.5f) + 1.0f);

        FocusBorderNode.Size     = new Vector2(MathF.Max(0.0f, Width - 40.0f), Height + 4.0f);
        FocusBorderNode.Position = new Vector2(-3.0f,                          (Height - FocusBorderNode.Height) * 0.5f);

        BackgroundNode.Width    = MathF.Max(0.0f, Width - 46.0f);
        BackgroundNode.Position = new Vector2(0.0f, (Height - BackgroundNode.Height) * 0.5f);

        AddButton.Position      = new Vector2(MathF.Max(0.0f, Width - 50.0f), (Height - AddButton.Height)      * 0.5f);
        SubtractButton.Position = new Vector2(MathF.Max(0.0f, Width - 28.0f), (Height - SubtractButton.Height) * 0.5f);

        CursorNode.Height   = Height;
        CursorNode.Position = new Vector2(0.0f, 1.0f);
    }

    /// <inheritdoc />
    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();

        var useThemeColor = ResolvedStyle.UseThemeColor;
        var focusColorID  = ResolvedStyle.NumericInput.FocusColorID;

        if (ValueTextNode.TextColorID is { } colorID)
            AddonThemeManager.RefreshColor(ref Component->DefaultTextColor, colorID, ref previousDefaultColor, useThemeColor);

        if (Component->IsActive)
            AddonThemeManager.RefreshColor(ref ValueTextNode.Node->TextColor, focusColorID, ref previousFocusColor, useThemeColor);

        var focusColor = AtkUIColorHolder.Instance()->GetColorByte(focusColorID, useThemeColor);
        previousFocusColor                  = focusColor;
        Component->FocusColor               = focusColor;
        Component->InputDataBase.FocusColor = focusColor;
        Component->Data.FocusColor          = focusColor;
        Data->FocusColor                    = focusColor;
    }

    /// <inheritdoc />
    protected override void OnReceiveEvent
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        switch (eventType)
        {
            case AtkEventType.FocusStart:
            {
                var textInput = AtkStage.Instance()->AtkInputManager->TextInput;

                if (!isInputSanitizationFlagsOverridden)
                {
                    previousInputSanitizationFlags     = textInput->InputSanitizationFlags;
                    isInputSanitizationFlagsOverridden = true;
                }

                base.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);

                textInput->InputSanitizationFlags |= AllowedEntities.Numbers | AllowedEntities.SpecialCharacters;

                return;
            }
            case AtkEventType.FocusStop:
            {
                pendingInputText     = ValueTextNode.Node->NodeText.ToString();
                pendingPreviousValue = Component->Value;

                base.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);

                if (isInputSanitizationFlagsOverridden)
                {
                    AtkStage.Instance()->AtkInputManager->TextInput->InputSanitizationFlags = previousInputSanitizationFlags;
                    isInputSanitizationFlagsOverridden                                      = false;
                }

                ApplyCommittedValue();

                return;
            }
            case AtkEventType.InputReceived:
                pendingInputText     = ValueTextNode.Node->NodeText.ToString();
                pendingPreviousValue = Component->Value;
                break;
        }

        base.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);

        ApplyCommittedValue();

        if (eventType is AtkEventType.InputReceived)
            OnInputComplete?.Invoke(Value);
    }

    private void ApplyCommittedValue()
    {
        if (pendingInputText is not { } inputText)
            return;

        pendingInputText = null;

        if (GetCommittedValue(inputText) is { } value && value != Component->Value)
            Component->InnerSetValue(value, true, false);
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    private void ApplyStyle(UIStyle style)
    {
        var spec = style.NumericInput;
        BackgroundNode.NineGrid  = spec.Background;
        FocusBorderNode.NineGrid = spec.FocusBorder;

        if (CursorNode is CursorNode cursor)
            cursor.CursorImageNode.Texture = spec.Cursor;

        if (AddButton is ButtonNode addBtn)
            addBtn.Texture = spec.AddButton;

        if (SubtractButton is ButtonNode subBtn)
            subBtn.Texture = spec.SubtractButton;

        ValueTextNode.Role = spec.ValueRole;

        var focusColor = AtkUIColorHolder.Instance()->GetColorByte(spec.FocusColorID, style.UseThemeColor);
        previousFocusColor = focusColor;
        Data->FocusColor   = focusColor;

        if (Component != null)
        {
            if (ValueTextNode.TextColorID is { } colorID)
                AddonThemeManager.RefreshColor(ref Component->DefaultTextColor, colorID, ref previousDefaultColor, style.UseThemeColor);

            Component->FocusColor               = focusColor;
            Component->InputDataBase.FocusColor = focusColor;
            Component->Data.FocusColor          = focusColor;
        }
    }

    private void ValueUpdateHandler()
    {
        if (pendingInputText is { } inputText)
        {
            pendingInputText = null;

            if (GetCommittedValue(inputText) is { } value)
            {
                if (value == pendingPreviousValue)
                {
                    Component->Value = value;

                    return;
                }

                if (value != Component->Value)
                {
                    Component->InnerSetValue(value, true, false);

                    return;
                }
            }
        }

        OnValueUpdate?.Invoke(Value);
    }

    private int? GetCommittedValue
    (
        string text
    )
    {
        if (ClampValue(ParseDigitValue(text)) != Component->Value)
            return null;

        return ClampValue(ParseSignedValue(text));
    }

    private int ClampValue
    (
        int value
    )
    {
        if (value < Min)
            value = Min;

        return value > Max ?
                   Max :
                   value;
    }

    private static int ParseDigitValue
    (
        string text
    )
    {
        var value = 0;

        foreach (var character in text)
        {
            if (character is >= '0' and <= '9')
                value = unchecked((value * 10) + (character - '0'));
        }

        return value;
    }

    private static int ParseSignedValue
    (
        string text
    )
    {
        var value    = 0L;
        var negative = false;

        foreach (var character in text)
        {
            switch (character)
            {
                case '-':
                    negative = true;

                    break;
                case >= '0' and <= '9':
                    value = Math.Min((value * 10) + (character - '0'), int.MaxValue);

                    break;
            }
        }

        return (int)(negative ?
                         -value :
                         value);
    }

    private void BuildTimelines()
    {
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

        BackgroundNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 9)
                .AddFrame(1, addColor: new Vector3(0, 0, 0), multiplyColor: new Vector3(100, 100, 100))
                .EndFrameSet()
                .BeginFrameSet(10, 19)
                .AddFrame(10, addColor: new Vector3(0,  0,  0),  multiplyColor: new Vector3(100, 100, 100))
                .AddFrame(12, addColor: new Vector3(20, 20, 20), multiplyColor: new Vector3(100, 100, 100))
                .EndFrameSet()
                .BeginFrameSet(20, 29)
                .AddFrame(20, addColor: new Vector3(0, 0, 0), multiplyColor: new Vector3(100, 100, 100))
                .EndFrameSet()
                .Build()
        );

        ValueTextNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 19)
                .AddFrame(1, alpha: 255)
                .EndFrameSet()
                .BeginFrameSet(20, 29)
                .AddFrame(20, alpha: 127)
                .EndFrameSet()
                .Build()
        );

        FocusBorderNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 0)
                .AddFrame(12, alpha: 255)
                .EndFrameSet()
                .Build()
        );

        CursorNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 15)
                .AddLabel(1,  101, AtkTimelineJumpBehavior.Start,       0)
                .AddLabel(15, 0,   AtkTimelineJumpBehavior.LoopForever, 101)
                .EndFrameSet()
                .BeginFrameSet(1, 19)
                .AddEmptyFrame(1)
                .EndFrameSet()
                .Build()
        );
    }
}
