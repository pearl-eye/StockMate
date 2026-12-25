using System.Numerics;
using System.Runtime.InteropServices;
using AddonToolkit.BaseTypes;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using AddonToolkit.Internal.Parts;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

public unsafe class TextInputNode : ComponentNode<AtkComponentTextInput, AtkUldComponentDataTextInput>
{
    private readonly AtkComponentInputBase.CallbackDelegate pinnedCallbackFunction;
    private readonly CursorNode                             cursorNode;
    private readonly TextInputSelectionListNode             selectionListNode;

    private int   focusVersion;
    private float minimumHeight;
    private float lastHeight;
    private bool  isUpdatingHeight;
    private bool  isFocusedSession;
    private bool  hasCompletedSession = true;

    public TextInputNode(bool multiLine = false)
    {
        SetInternalComponentType(ComponentType.TextInput);
        Component->UldManager.ResourceFlags |= AtkUldManagerResourceFlag.AssetsHaveThemeSupport;

        BackgroundNode = new NineGridNode
        {
            NodeID = 19,
            Size   = new Vector2(152.0f, 28.0f)
        };
        BackgroundNode.AttachNode(this);

        FocusBorderNode = new NineGridNode
        {
            NodeID = 18,
            Size   = new Vector2(152.0f, 28.0f)
        };
        FocusBorderNode.AttachNode(this);

        TextLimitsNode = new TextNode
        {
            NodeID        = 17,
            Position      = new Vector2(-24.0f, 6.0f),
            Size          = new Vector2(170.0f, 19.0f),
            FontType      = FontType.MiedingerMed,
            FontSize      = 14,
            AlignmentType = (AlignmentType)21
        };
        TextLimitsNode.AttachNode(this);

        CurrentTextNode = new TextNode
        {
            NodeID        = 16,
            Position      = new Vector2(10.0f,  6.0f),
            Size          = new Vector2(132.0f, 18.0f),
            AlignmentType = AlignmentType.TopLeft,
            Role          = UITextRole.Input
        };
        CurrentTextNode.AddTextFlags(TextFlags.OverflowHidden);
        CurrentTextNode.AttachNode(this);

        selectionListNode = new TextInputSelectionListNode
        {
            NodeID   = 4,
            Position = new Vector2(0.0f,   22.0f),
            Size     = new Vector2(186.0f, 208.0f)
        };
        selectionListNode.AttachNode(this);

        cursorNode = new CursorNode
        {
            NodeID   = 2,
            Position = new Vector2(10.0f, 2.0f),
            Size     = new Vector2(4.0f,  24.0f),
            OriginY  = 4.0f
        };
        cursorNode.AttachNode(this);

        PlaceholderTextNode = new TextNode
        {
            Position      = new Vector2(10.0f,  6.0f),
            Size          = new Vector2(132.0f, 18.0f),
            AlignmentType = AlignmentType.TopLeft,
            Role          = UITextRole.Placeholder
        };
        PlaceholderTextNode.AddTextFlags(TextFlags.OverflowHidden);
        PlaceholderTextNode.AttachNode(this);

        ApplyStyle(ResolvedStyle);

        Data->Nodes[0]  = CurrentTextNode.NodeID;
        Data->Nodes[1]  = BackgroundNode.NodeID;
        Data->Nodes[2]  = cursorNode.NodeID;
        Data->Nodes[3]  = selectionListNode.NodeID;
        Data->Nodes[4]  = selectionListNode.Buttons[8].NodeID;
        Data->Nodes[5]  = selectionListNode.Buttons[7].NodeID;
        Data->Nodes[6]  = selectionListNode.Buttons[6].NodeID;
        Data->Nodes[7]  = selectionListNode.Buttons[5].NodeID;
        Data->Nodes[8]  = selectionListNode.Buttons[4].NodeID;
        Data->Nodes[9]  = selectionListNode.Buttons[3].NodeID;
        Data->Nodes[10] = selectionListNode.Buttons[2].NodeID;
        Data->Nodes[11] = selectionListNode.Buttons[1].NodeID;
        Data->Nodes[12] = selectionListNode.Buttons[0].NodeID;
        Data->Nodes[13] = selectionListNode.LabelNode.NodeID;
        Data->Nodes[14] = selectionListNode.BackgroundNode.NodeID;
        Data->Nodes[15] = TextLimitsNode.NodeID;

        Data->CandidateColor = new ByteColor
        {
            R = 66
        };
        Data->IMEColor = new ByteColor
        {
            R = 67
        };
        Data->FocusColor = AtkUIColorHolder.Instance()->GetColorByte(ResolvedStyle.TextInput.FocusColorID, ResolvedStyle.UseThemeColor);

        Data->Flags1  = TextInputFlags1.EnableIME        | TextInputFlags1.AllowUpperCase | TextInputFlags1.AllowLowerCase;
        Data->Flags2  = TextInputFlags2.AllowNumberInput | TextInputFlags2.AllowSymbolInput;
        Data->MaxLine = 1;

        if (multiLine)
        {
            Data->Flags2                    |= TextInputFlags2.MultiLine | TextInputFlags2.WordWrap;
            Data->MaxLine                   =  byte.MaxValue;
            Data->MaxByte                   =  ushort.MaxValue;
            CurrentTextNode.LineSpacing     =  14;
            PlaceholderTextNode.LineSpacing =  14;
            TextLimitsNode.AlignmentType    =  AlignmentType.BottomRight;
        }

        AllowEnterToComplete = !multiLine;

        LoadTimelines();

        InitializeComponentEvents();

        PlaceholderTextNode.TextFlags = CurrentTextNode.TextFlags;
        EnableCompletion              = false;
        Component->EnableTabCallback  = true;
        Size                          = new Vector2(152.0f, 28.0f);

        pinnedCallbackFunction = OnCallback;
        Component->Callback =
            (delegate* unmanaged<AtkUnitBase*, InputCallbackType, CStringPointer, CStringPointer, int, InputCallbackResult>)Marshal.GetFunctionPointerForDelegate
                (pinnedCallbackFunction);

        ShowLimitText = false;
        minimumHeight = Height;
        lastHeight    = Height;
    }

    /// <summary>
    ///     Not intended for public use, but it's here if you absolutely need it.
    /// </summary>
    public NineGridNode BackgroundNode { get; }

    /// <inheritdoc />
    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();

        var focusColor = AtkUIColorHolder.Instance()->GetColorByte(ResolvedStyle.TextInput.FocusColorID, ResolvedStyle.UseThemeColor);
        Component->InputDataBase.FocusColor     = focusColor;
        Component->ComponentTextData.FocusColor = focusColor;
        Data->FocusColor                        = focusColor;
    }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplyStyle(style);
    }

    private void ApplyStyle(UIStyle style)
    {
        var spec = style.TextInput;
        BackgroundNode.NineGrid                   = spec.Background;
        FocusBorderNode.NineGrid                  = spec.FocusBorder;
        cursorNode.CursorImageNode.Texture        = spec.Cursor;
        selectionListNode.BackgroundNode.NineGrid = spec.SelectionListBackground;

        CurrentTextNode.Role     = spec.TextRole;
        PlaceholderTextNode.Role = spec.PlaceholderRole;

        var focusColor = AtkUIColorHolder.Instance()->GetColorByte(spec.FocusColorID, style.UseThemeColor);
        Data->FocusColor = focusColor;

        if (Component != null)
        {
            Component->InputDataBase.FocusColor     = focusColor;
            Component->ComponentTextData.FocusColor = focusColor;
        }
    }

    public TextNode CurrentTextNode { get; }

    public ResNode CursorNode => cursorNode;

    public NineGridNode FocusBorderNode { get; }

    public TextNode TextLimitsNode { get; }

    public TextNode PlaceholderTextNode { get; }

    public bool AutoUpdateHeight
    {
        get;
        set
        {
            if (field == value)
                return;

            field         = value;
            minimumHeight = Height;
            UpdateHeightForContent();
        }
    }

    public Action<float>? HeightChanged { get; set; }

    public override Vector2 PreferredSize => new(152.0f, 28.0f);

    public override Vector2 MinimumSize => new(40.0f, 22.0f);

    /// <inheritdoc />
    protected override AtkResNode* OnGetFocusNode(AtkComponentBase* thisPtr) =>
        BackgroundNode;

    public void ApplySearchPlaceholder()
    {
        PlaceholderStringID = 325;
        SheetType           = NodeData.SheetType.Addon;
        Component->UldManager.SetupText();
    }

    public void UpdateHeightForContent()
    {
        if (!AutoUpdateHeight ||
            isUpdatingHeight)
            return;

        var textHeight    = CurrentTextNode.GetTextDrawSize().Y;
        var contentHeight = MathF.Ceiling(MathF.Max(minimumHeight, MathF.Max(textHeight, CurrentTextNode.LineSpacing) + 20.0f));
        contentHeight = MathF.Min(contentHeight, ushort.MaxValue);

        if (MathF.Abs(Height - contentHeight) < 0.5f)
            return;

        isUpdatingHeight = true;

        try
        {
            Height = contentHeight;
        }
        finally
        {
            isUpdatingHeight = false;
        }

        HeightChanged?.Invoke(Height);
    }

    /// <summary>
    ///     Gets whether this node is being focused.
    /// </summary>
    public bool IsFocused
        => Component->IsActive && AtkStage.Instance()->AtkInputManager->FocusedNode == Component->CollisionNode;

    /// <summary>
    ///     Gets or sets the maximum number of characters allowed.
    /// </summary>
    public int MaxCharacters
    {
        get => (int)Component->ComponentTextData.MaxChar;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Data->MaxChar = (uint)value;
            Component->SetMaxChar(value);
        }
    }

    /// <summary>
    ///     Gets or sets the maximum number of UTF-8 bytes allowed.
    /// </summary>
    public uint MaxBytes
    {
        get => Component->ComponentTextData.MaxByte;
        set
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, (uint)int.MaxValue);
            Data->MaxByte = value;
            Component->SetMaxByte((int)value);
        }
    }

    /// <summary>
    ///     Gets or sets the maximum number of lines allowed.
    /// </summary>
    public uint MaxLines
    {
        get => Component->ComponentTextData.MaxLine;
        set
        {
            Data->MaxLine = Math.Min(value, byte.MaxValue);
            Component->SetMaxLine(Data->MaxLine);
        }
    }

    /// <summary>
    ///     Gets or sets whether the text input's character, line, or byte limit should be shown.
    /// </summary>
    public bool ShowLimitText
    {
        get => TextLimitsNode.IsVisible;
        set
        {
            Data->Nodes[15] = value ?
                                  TextLimitsNode.NodeID :
                                  0;
            Component->ComponentTextData.Nodes[15] = Data->Nodes[15];
            Component->AvailableLinesTextNode = value ?
                                                    TextLimitsNode.Node :
                                                    null;
            TextLimitsNode.IsVisible = value;
        }
    }

    /// <summary>
    ///     Gets or sets the text input flags.
    /// </summary>
    public TextInputFlags Flags
    {
        get => (TextInputFlags)((byte)Component->ComponentTextData.Flags1 | ((byte)Component->ComponentTextData.Flags2 << 8));
        set
        {
            if ((value & TextInputFlags.AutoMaxWidth) != 0)
                value |= TextInputFlags.WordWrap;

            if ((value & TextInputFlags.MultiLine) != 0)
                value &= ~TextInputFlags.EnableHistory;

            Component->ComponentTextData.Flags1 = (TextInputFlags1)((ushort)value & 0xFF);
            Component->ComponentTextData.Flags2 = (TextInputFlags2)((ushort)value >> 8);
            Component->ToggleUpperCase((value    & TextInputFlags.AllowUpperCase)   != 0);
            Component->ToggleLowerCase((value    & TextInputFlags.AllowLowerCase)   != 0);
            Component->ToggleNumberInput((value  & TextInputFlags.AllowNumberInput) != 0);
            Component->ToggleSymbolInput((value  & TextInputFlags.AllowSymbolInput) != 0);
            Component->ToggleIME((value          & TextInputFlags.EnableIme)        != 0);
            Component->ToggleDictionary((value   & TextInputFlags.EnableDictionary) != 0);
            Component->ToggleCapitalize((value   & TextInputFlags.Capitalize)       != 0);
            Component->ToggleEscapeClears((value & TextInputFlags.EscapeClears)     != 0);

            Data->Flags1 = Component->ComponentTextData.Flags1;
            Data->Flags2 = Component->ComponentTextData.Flags2;

            var textFlags = CurrentTextNode.TextFlags & ~(TextFlags.WordWrap | TextFlags.MultiLine);
            if ((value & TextInputFlags.WordWrap) != 0)
                textFlags |= TextFlags.WordWrap;
            if ((value & (TextInputFlags.WordWrap | TextInputFlags.MultiLine)) != 0)
                textFlags |= TextFlags.MultiLine;

            CurrentTextNode.TextFlags     = textFlags;
            PlaceholderTextNode.TextFlags = textFlags;
            OnTextChanged();
        }
    }

    /// <summary>
    ///     Gets or sets if auto-translate/completion should be shown when pressing Tab.
    /// </summary>
    public bool EnableCompletion
    {
        get => Component->EnableCompletion;
        set
        {
            Component->ToggleDictionary(value);
            Data->Flags1 = Component->ComponentTextData.Flags1;
        }
    }

    /// <summary>
    ///     Gets or sets whether sound effects should be enabled when selecting or unselecting the node.
    /// </summary>
    public bool EnableFocusSounds
    {
        get => Component->EnableFocusSounds;
        set => Component->EnableFocusSounds = value;
    }

    /// <summary>
    ///     Gets or sets whether pressing Enter should trigger input completion.
    /// </summary>
    protected internal virtual bool AllowEnterToComplete { get; set; } = true;

    /// <summary>
    ///     Gets or sets the current text input.
    /// </summary>
    public virtual ReadOnlySeString String
    {
        get => Component->EvaluatedString.AsSpan();
        set
        {
            Component->SetText(value);
            OnTextChanged();
        }
    }

    /// <summary>
    ///     Gets or sets a string to be used as a placeholder when nothing has been input yet, or the input has been removed.
    /// </summary>
    public string? PlaceholderString
    {
        get;
        set
        {
            field = value;
            if (value is not null)
                PlaceholderTextNode.String = value;
            UpdatePlaceholderVisibility();
        }
    }

    /// <summary>
    ///     TextId of the placeholder string to load from <see cref="SheetType" />.
    /// </summary>
    public uint PlaceholderStringID
    {
        get => PlaceholderTextNode.TextID;
        set
        {
            PlaceholderTextNode.TextID = value;
            UpdatePlaceholderVisibility();
        }
    }

    /// <summary>
    ///     Gets or sets which data sheet to use to resolve <see cref="PlaceholderStringID" />.
    /// </summary>
    public NodeData.SheetType SheetType
    {
        get => PlaceholderTextNode.SheetType;
        set => PlaceholderTextNode.SheetType = value;
    }

    /// <summary>
    ///     Gets or sets whether the text input's border should be reddened to indicate an error.
    /// </summary>
    public bool IsError
    {
        get => FocusBorderNode.MultiplyColor == new Vector3(1.0f, 0.6f, 0.6f);
        set => FocusBorderNode.MultiplyColor = value ?
                                                   new Vector3(1.0f, 0.6f, 0.6f) :
                                                   Vector3.One;
    }

    /// <summary>
    ///     Gets or sets whether all text should be selected when this element becomes focused.
    /// </summary>
    public bool AutoSelectAll { get; set; } = true;

    /// <summary>
    ///     输入内容发生变化时触发的回调，每次键入或删除字符均会调用。
    /// </summary>
    public virtual Action<ReadOnlySeString>? OnInputReceived { get; set; }

    /// <summary>
    ///     按下回车键确认输入时触发的回调。
    /// </summary>
    public Action<ReadOnlySeString>? OnInputComplete { get; set; }

    /// <summary>
    ///     本次编辑结束并提交时触发的回调（回车确认、Tab 或失焦时均会触发，单次编辑内仅触发一次，按 Escape 取消时不触发）。
    /// </summary>
    public Action<ReadOnlySeString>? OnInputCommitted { get; set; }

    /// <summary>
    ///     按下 Escape 键取消输入时触发的回调。
    /// </summary>
    public Action? OnEscapeEntered { get; set; }

    /// <summary>
    ///     按下 Tab 键时触发的回调。
    /// </summary>
    public Action? OnTabEntered { get; set; }

    /// <summary>
    ///     输入框获得焦点时触发的回调。
    /// </summary>
    public Action? OnFocused { get; set; }

    /// <summary>
    ///     输入框失去焦点时触发的回调（单次聚焦周期内仅触发一次）。
    /// </summary>
    public Action? OnUnfocused { get; set; }

    /// <summary>
    ///     Clears the focus from this node.
    /// </summary>
    public void ClearFocus()
    {
        if (IsFocused)
            AtkStage.Instance()->AtkInputManager->SetFocus(null, Component->OwnerAddon, 0);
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
        base.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
        if (IsDisposed) return;

        try
        {
            switch (eventType)
            {
                case AtkEventType.FocusStart:
                    if (IsFocused)
                    {
                        isFocusedSession    = true;
                        hasCompletedSession = false;
                        OnInputFocusStarted();
                    }

                    break;
                case AtkEventType.FocusStop:
                    focusVersion++;
                    UpdatePlaceholderVisibility();
                    CommitPendingInput();
                    NotifyUnfocused();
                    break;
            }
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }
    }

    protected virtual void OnTextChanged()
    {
        UpdatePlaceholderVisibility();
        UpdateHeightForContent();
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        BackgroundNode.Size      = Size;
        FocusBorderNode.Size     = Size;
        PlaceholderTextNode.Size = Vector2.Max(new Vector2(Width - 20.0f, Height - 10.0f), Vector2.Zero);
        TextLimitsNode.Size      = Vector2.Max(new Vector2(Width + 18.0f, Height - 9.0f),  Vector2.Zero);
        CurrentTextNode.Size     = PlaceholderTextNode.Size;
        selectionListNode.Y      = Height - 6.0f;

        if (!isUpdatingHeight &&
            MathF.Abs(Height - lastHeight) >= 0.5f)
            minimumHeight = Height;

        lastHeight = Height;
        UpdateHeightForContent();
    }

    /// <inheritdoc />
    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (!disposing) return;

        focusVersion++;
        if (!isNativeDestructor)
            Component->Callback = null;

        base.Dispose(disposing, isNativeDestructor);
        GC.KeepAlive(pinnedCallbackFunction);
    }

    private InputCallbackResult OnCallback
    (
        AtkUnitBase*      addon,
        InputCallbackType type,
        CStringPointer    rawString,
        CStringPointer    evaluatedString,
        int               eventKind
    )
    {
        try
        {
            switch (type)
            {
                case InputCallbackType.Enter:
                    if (!AllowEnterToComplete)
                        return InputCallbackResult.InsertLineBreak;

                    var completedString = String;
                    hasCompletedSession = true;
                    ClearFocus();
                    OnInputComplete?.Invoke(completedString);

                    if (!IsDisposed)
                        OnInputCommitted?.Invoke(completedString);

                    break;

                case InputCallbackType.TextChanged:
                    var receivedString = String;
                    hasCompletedSession = false;
                    OnTextChanged();
                    OnInputReceived?.Invoke(receivedString);
                    break;

                case InputCallbackType.Escape:
                    hasCompletedSession = true;
                    OnEscapeEntered?.Invoke();
                    break;

                case InputCallbackType.FocusLost:
                    CommitPendingInput();
                    NotifyUnfocused();
                    break;

                case InputCallbackType.Tab:
                    OnTabEntered?.Invoke();
                    CommitPendingInput();
                    break;
            }

            return InputCallbackResult.None;
        }
        catch (Exception e)
        {
            DLog.Error(e);
            return InputCallbackResult.None;
        }
    }

    private void CommitPendingInput()
    {
        if (hasCompletedSession)
            return;

        hasCompletedSession = true;
        OnInputCommitted?.Invoke(String);
    }

    private void NotifyUnfocused()
    {
        if (!isFocusedSession)
            return;

        isFocusedSession = false;
        OnUnfocused?.Invoke();
    }

    private void OnInputFocusStarted()
    {
        var version = ++focusVersion;
        PlaceholderTextNode.IsVisible = false;

        if (AutoSelectAll && Component->EvaluatedString.Length > 0)
        {
            IFramework.Instance().RunOnTick
            (
                () =>
                {
                    if (IsDisposed || focusVersion != version || !IsFocused) return;

                    var keyModifiers = new AtkTextInput.KeyModifiers
                    {
                        IsControlDown = true
                    };

                    AtkStage.Instance()->AtkInputManager->TextInput->ProcessKeyShortcut(SeVirtualKey.A, &keyModifiers);
                },
                delayTicks: 1
            );
        }

        OnFocused?.Invoke();
    }

    private void UpdatePlaceholderVisibility() =>
        PlaceholderTextNode.IsVisible = !IsFocused && String.IsEmpty && (!PlaceholderString.IsNullOrEmpty() || PlaceholderStringID != 0);

    private void LoadTimelines()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 29)
                .AddLabelPair(1,  9,  17)
                .AddLabelPair(10, 19, 18)
                .AddLabelPair(20, 29, 7)
                .EndFrameSet()
                .Build()
        );

        BackgroundNode.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1, 9, 1, alpha: 255)
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 255)
                .AddFrame(12, alpha: 255)
                .EndFrameSet()
                .AddFrameSetWithFrame(20, 29, 20, alpha: 127)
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

        TextLimitsNode.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1, 9, 1, alpha: 102)
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 102)
                .AddFrame(12, alpha: 127)
                .EndFrameSet()
                .AddFrameSetWithFrame(20, 29, 20, alpha: 76)
                .Build()
        );

        CursorNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 15)
                .AddLabel(1,  101, AtkTimelineJumpBehavior.Start,       0)
                .AddLabel(15, 0,   AtkTimelineJumpBehavior.LoopForever, 101)
                .EndFrameSet()
                .Build()
        );
    }
}
