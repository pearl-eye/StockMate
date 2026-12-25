using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;

namespace AddonToolkit.Nodes;

public sealed class VectorInputNode : ResNode
{
    private readonly FlexLayoutNode     layout;
    private readonly NumericInputNode[] inputs;
    private readonly int[]              values;

    private bool suppressCallbacks;

    public VectorInputNode(int dimensions = 2)
    {
        var count = Math.Clamp(dimensions, 2, 4);
        inputs = new NumericInputNode[count];
        values = new int[count];

        layout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            CrossAlign  = LayoutAlignment.Stretch,
            Height      = DEFAULT_HEIGHT
        };

        for (var index = 0; index < count; index++)
        {
            var captured = index;
            var input = new NumericInputNode
            {
                OnValueUpdate = value => HandleComponentUpdated(captured, value)
            };
            inputs[index] = input;
            layout.AddNode(input, LayoutItemOptions.FillWidth);
        }

        layout.AttachNode(this);
        Height = DEFAULT_HEIGHT;
    }

    public int Dimensions => inputs.Length;

    public Vector2 Vector2Value
    {
        get => new(values[0], values[1]);
        set => SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y)], true);
    }

    public Vector3 Vector3Value
    {
        get => new
        (
            values[0],
            values[1],
            Dimensions >= 3 ?
                values[2] :
                0
        );
        set => SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y), int.CreateSaturating(value.Z)], true);
    }

    public Vector4 Vector4Value
    {
        get => new
        (
            values[0],
            values[1],
            Dimensions >= 3 ?
                values[2] :
                0,
            Dimensions >= 4 ?
                values[3] :
                0
        );
        set => SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y), int.CreateSaturating(value.Z), int.CreateSaturating(value.W)], true);
    }

    public Action<Vector4>? OnValueChanged { get; set; }

    public override Vector2 PreferredSize => new(Dimensions * 80.0f, DEFAULT_HEIGHT);

    public override Vector2 MinimumSize => new(Dimensions * 64.0f, 20.0f);

    public void SetMin(params int[] minValues)
    {
        var count = Math.Min(minValues.Length, inputs.Length);
        suppressCallbacks = true;

        try
        {
            for (var index = 0; index < count; index++)
                inputs[index].Min = minValues[index];
        }
        finally
        {
            suppressCallbacks = false;
        }

        SyncValues(true);
    }

    public void SetMax(params int[] maxValues)
    {
        var count = Math.Min(maxValues.Length, inputs.Length);
        suppressCallbacks = true;

        try
        {
            for (var index = 0; index < count; index++)
                inputs[index].Max = maxValues[index];
        }
        finally
        {
            suppressCallbacks = false;
        }

        SyncValues(true);
    }

    public void SetValueSilent(Vector2 value) =>
        SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y)], false);

    public void SetValueSilent(Vector3 value) =>
        SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y), int.CreateSaturating(value.Z)], false);

    public void SetValueSilent(Vector4 value) =>
        SetValues([int.CreateSaturating(value.X), int.CreateSaturating(value.Y), int.CreateSaturating(value.Z), int.CreateSaturating(value.W)], false);

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        layout.Size = Size;
    }

    private void HandleComponentUpdated(int index, int value)
    {
        if (suppressCallbacks)
            return;

        if (values[index] == value)
            return;

        values[index] = value;
        OnValueChanged?.Invoke(Vector4Value);
    }

    private void SetValues(ReadOnlySpan<int> targetValues, bool notify)
    {
        var count = Math.Min(targetValues.Length, inputs.Length);
        suppressCallbacks = true;

        try
        {
            for (var index = 0; index < count; index++)
                inputs[index].SetValueSilent(targetValues[index]);
        }
        finally
        {
            suppressCallbacks = false;
        }

        SyncValues(notify);
    }

    private void SyncValues(bool notify)
    {
        var changed = false;

        for (var index = 0; index < inputs.Length; index++)
        {
            if (values[index] == inputs[index].Value)
                continue;

            values[index] = inputs[index].Value;
            changed       = true;
        }

        if (notify &&
            changed)
            OnValueChanged?.Invoke(Vector4Value);
    }

    #region 常量

    private const float DEFAULT_HEIGHT = 24.0f;

    #endregion
}
