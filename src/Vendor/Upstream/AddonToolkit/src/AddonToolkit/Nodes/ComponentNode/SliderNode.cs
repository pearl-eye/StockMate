using System.Globalization;
using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Internal.Parts;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public unsafe class SliderNode : ComponentNode<AtkComponentSlider, AtkUldComponentDataSlider>
{
    private readonly NineGridNode               progressTextureNode;
    private readonly SliderBackgroundButtonNode backgroundButtonNode;
    private readonly SliderForegroundButtonNode foregroundButtonNode;

    private float            min;
    private float            max  = 100.0f;
    private float            step = 1.0f;
    private float            value;
    private int?             explicitDecimalDigits;
    private int              nativeDecimalDigits;
    private int              lastNativeValue;
    private double           scaleFactor = 1.0;
    private NumberFormatInfo formatInfo  = CreateFormatInfo(0);
    private bool             showValue   = true;

    public SliderNode()
    {
        SetInternalComponentType(ComponentType.Slider);

        backgroundButtonNode = new SliderBackgroundButtonNode();
        backgroundButtonNode.AttachNode(this);

        progressTextureNode = new NineGridNode
        {
            TexturePath        = SLIDER_TEXTURE,
            TextureCoordinates = new Vector2(16.0f, 8.0f),
            TextureSize        = new Vector2(40.0f, 7.0f),
            Height             = 7.0f,
            Y                  = 4.0f,
            LeftOffset         = 8.0f,
            RightOffset        = 8.0f
        };
        progressTextureNode.AttachNode(this);

        foregroundButtonNode = new SliderForegroundButtonNode
        {
            Size = new Vector2(16.0f, 16.0f)
        };
        foregroundButtonNode.AttachNode(this);

        ValueNode = new TextNode
        {
            Size          = new Vector2(24.0f, 16.0f),
            FontType      = FontType.Axis,
            FontSize      = VALUE_FONT_SIZE,
            AlignmentType = AlignmentType.TopLeft,
            TextFlags     = TextFlags.AutoAdjustNodeSize
        };
        ValueNode.AttachNode(this);

        Data->Step     = 1;
        Data->Min      = 0;
        Data->Max      = 100;
        Data->OfffsetL = DEFAULT_OFFSET_LEFT;
        Data->OffsetR  = DEFAULT_OFFSET_RIGHT;

        Data->Nodes[0] = progressTextureNode.NodeID;
        Data->Nodes[1] = foregroundButtonNode.NodeID;
        Data->Nodes[2] = 0;
        Data->Nodes[3] = backgroundButtonNode.NodeID;

        BuildTimelines();
        InitializeComponentEvents();

        Component->SliderSize = 220;
        Component->OffsetR    = DEFAULT_OFFSET_RIGHT;
        Component->OffsetL    = DEFAULT_OFFSET_LEFT;

        AddEvent(AtkEventType.SliderValueUpdate, ValueChangedHandler);
        FocusNode = foregroundButtonNode;

        SyncNativeState(false);
        ApplySliderStyle(ResolvedStyle);
    }

    public TextNode ValueNode { get; }

    public Action<float>? OnValueChanged { get; set; }

    public int DecimalDigits
    {
        get => explicitDecimalDigits ?? nativeDecimalDigits;
        set
        {
            var clamped = Math.Clamp(value, 0, MAX_DECIMAL_DIGITS);
            if (explicitDecimalDigits == clamped)
                return;

            explicitDecimalDigits = clamped;
            SyncNativeState(false);
        }
    }

    public bool ShowValue
    {
        get => showValue;
        set
        {
            if (showValue == value)
                return;

            showValue = value;
            SyncValueNodeState();
            UpdateLayout();
            Component->SetValue(Component->Value, false);
            UpdateFormattedText();
        }
    }

    public float Min
    {
        get => min;
        set
        {
            if (!float.IsFinite(value))
                return;

            min = value;
            SyncNativeState(false);
        }
    }

    public float Max
    {
        get => max;
        set
        {
            if (!float.IsFinite(value))
                return;

            max = value;
            SyncNativeState(false);
        }
    }

    public float Step
    {
        get => step;
        set
        {
            if (!float.IsFinite(value) ||
                value <= 0.0f)
                return;

            step = value;
            SyncNativeState(false);
        }
    }

    public float Value
    {
        get => FromNative(Component->Value);
        set
        {
            if (!float.IsFinite(value))
                return;

            this.value = ClampLogicalValue(value);
            Component->SetValue(ToNative(this.value));
            lastNativeValue = Component->Value;
            UpdateFormattedText();
        }
    }

    public int IntValue
    {
        get => (int)MathF.Round(Value);
        set => Value = value;
    }

    public override Vector2 PreferredSize => new(220.0f, 20.0f);

    public override Vector2 MinimumSize => new(80.0f, 16.0f);

    public void SetValueSilent(float value)
    {
        if (!float.IsFinite(value))
            return;

        this.value = ClampLogicalValue(value);
        Component->SetValue(ToNative(this.value), false);
        lastNativeValue = Component->Value;
        UpdateFormattedText();
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateLayout();
        Component->SetValue(Component->Value, false);
    }

    /// <summary>当前节点生效的界面风格发生变化时更新滑动条皮肤。</summary>
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplySliderStyle(style);
    }

    private void ApplySliderStyle(UIStyle style)
    {
        var spec = style.Slider;
        backgroundButtonNode.BackgroundTexture.NineGrid = spec.Track;
        progressTextureNode.NineGrid                    = spec.Fill;
        progressTextureNode.Height                      = spec.FillHeight;
        progressTextureNode.Y                           = spec.FillOffsetY;
        foregroundButtonNode.HandleNode.Texture         = spec.Handle;
        foregroundButtonNode.Size                       = spec.HandleSize;
        ValueNode.Role                                  = spec.ValueRole;
    }

    private int ToNative(float logicalValue) =>
        (int)Math.Clamp(Math.Round(logicalValue * scaleFactor), int.MinValue, int.MaxValue);

    private float FromNative(int nativeValue) =>
        (float)(nativeValue / scaleFactor);

    private float ClampLogicalValue(float logicalValue) =>
        max >= min ?
            Math.Clamp(logicalValue, min, max) :
            min;

    private void SyncNativeState(bool dispatchEvent)
    {
        var inferredDigits = Math.Max(InferDecimalDigits(step), Math.Max(InferDecimalDigits(min), InferDecimalDigits(max)));
        var displayDigits  = explicitDecimalDigits ?? inferredDigits;
        var targetDigits   = Math.Max(displayDigits, inferredDigits);

        nativeDecimalDigits = ComputeSafeDecimalDigits(targetDigits);
        scaleFactor         = Math.Pow(10.0, nativeDecimalDigits);

        if (formatInfo.NumberDecimalDigits != displayDigits)
            formatInfo = CreateFormatInfo(displayDigits);

        var nativeMin = ToNative(min);
        var nativeMax = ToNative(max);
        if (nativeMax < nativeMin)
            nativeMax = nativeMin;

        var nativeStep = Math.Max(1, ToNative(step));

        Component->MinValue = nativeMin;
        Component->MaxValue = nativeMax;
        Component->Steps    = nativeStep;

        value = ClampLogicalValue(value);
        Component->SetValue(ToNative(value), dispatchEvent);
        lastNativeValue = Component->Value;
        UpdateFormattedText();
    }

    private int ComputeSafeDecimalDigits(int targetDigits)
    {
        var digits   = Math.Clamp(targetDigits, 0, MAX_DECIMAL_DIGITS);
        var maxBound = Math.Max(Math.Abs((double)min), Math.Abs((double)max));
        var range    = Math.Abs((double)max - min);
        var limitRef = Math.Max(maxBound, range);

        while (digits                            > 0 &&
               limitRef * Math.Pow(10.0, digits) > MAX_NATIVE_VALUE)
            digits--;

        return digits;
    }

    private static int InferDecimalDigits(float logicalValue)
    {
        if (!float.IsFinite(logicalValue))
            return 0;

        var absValue = MathF.Abs(logicalValue);
        if (absValue == 0.0f)
            return 0;

        for (var digits = 0; digits < MAX_DECIMAL_DIGITS; digits++)
        {
            var scaled  = absValue * MathF.Pow(10.0f, digits);
            var rounded = MathF.Round(scaled);
            if (rounded                     > 0.0f &&
                MathF.Abs(scaled - rounded) <= FLOAT_PRECISION_EPSILON)
                return digits;
        }

        return MAX_DECIMAL_DIGITS;
    }

    private static NumberFormatInfo CreateFormatInfo(int digits) =>
        new()
        {
            NumberDecimalDigits = digits
        };

    private void ValueChangedHandler()
    {
        var nativeValue = Component->Value;
        if (nativeValue == lastNativeValue)
            return;

        lastNativeValue = nativeValue;
        value           = FromNative(nativeValue);
        UpdateFormattedText();
        OnValueChanged?.Invoke(value);
    }

    private void UpdateFormattedText()
    {
        if (!showValue)
        {
            ValueNode.String = string.Empty;
            return;
        }

        ValueNode.String = string.Format(formatInfo, "{0:F}", Value);
    }

    private void SyncValueNodeState()
    {
        ValueNode.IsVisible = showValue;
        ValueNode.FontSize = showValue ?
                                 VALUE_FONT_SIZE :
                                 (byte)0;

        if (!showValue)
            ValueNode.String = string.Empty;
    }

    private void UpdateLayout()
    {
        var trackHeight = MathF.Max(4.0f, Height                 * 0.5f);
        var trackY      = MathF.Max(0.0f, (Height - trackHeight) * 0.5f);
        var handleSize  = MathF.Max(8.0f, Height - 4.0f);

        float trackX;
        float trackWidth;
        short offsetL;
        short offsetR;

        if (showValue)
        {
            trackX     = 0.0f;
            trackWidth = MathF.Max(0.0f, Width - VALUE_AREA_WIDTH);
            offsetL    = DEFAULT_OFFSET_LEFT;
            offsetR    = DEFAULT_OFFSET_RIGHT;
        }
        else
        {
            var halfHandle = MathF.Ceiling(handleSize * 0.5f);
            trackX     = MathF.Max(0.0f, halfHandle - DEFAULT_OFFSET_LEFT);
            trackWidth = MathF.Max(0.0f, Width      - (trackX * 2.0f));
            offsetL    = (short)halfHandle;
            offsetR    = (short)halfHandle;
        }

        backgroundButtonNode.Size     = new Vector2(trackWidth, trackHeight);
        backgroundButtonNode.Position = new Vector2(trackX,     trackY);

        progressTextureNode.Size     = new Vector2(0.0f,   MathF.Max(1.0f, trackHeight - 1.0f));
        progressTextureNode.Position = new Vector2(trackX, trackY);

        foregroundButtonNode.Size     = new Vector2(handleSize, handleSize);
        foregroundButtonNode.Position = new Vector2(0.0f,       MathF.Max(0.0f, (Height - handleSize) * 0.5f));

        ValueNode.Size     = new Vector2(0.0f,                                        Height);
        ValueNode.Position = new Vector2(MathF.Max(0.0f, Width - VALUE_LABEL_OFFSET), 0.0f);

        Data->OfffsetL        = offsetL;
        Data->OffsetR         = offsetR;
        Component->OffsetL    = offsetL;
        Component->OffsetR    = offsetR;
        Component->SliderSize = (short)MathF.Max(0.0f, Width);
    }

    private void BuildTimelines()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 30)
                .AddLabel(1,  17, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(11, 18, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(21, 7,  AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build()
        );

        progressTextureNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 20)
                .AddFrame(1, alpha: 255)
                .EndFrameSet()
                .BeginFrameSet(21, 30)
                .AddFrame(21, alpha: 127)
                .EndFrameSet()
                .Build()
        );

        ValueNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 20)
                .AddFrame(1, alpha: 255)
                .EndFrameSet()
                .BeginFrameSet(21, 30)
                .AddFrame(21, alpha: 153)
                .EndFrameSet()
                .Build()
        );
    }

    #region 常量

    private const string SLIDER_TEXTURE          = "ui/uld/SliderGaugeHorizontalA.tex";
    private const float  VALUE_AREA_WIDTH        = 43.0f;
    private const float  VALUE_LABEL_OFFSET      = 38.0f;
    private const byte   VALUE_FONT_SIZE         = 12;
    private const short  DEFAULT_OFFSET_LEFT     = 4;
    private const short  DEFAULT_OFFSET_RIGHT    = 50;
    private const int    MAX_DECIMAL_DIGITS      = 4;
    private const double MAX_NATIVE_VALUE        = 500_000_000.0;
    private const float  FLOAT_PRECISION_EPSILON = 1e-4f;

    #endregion
}
