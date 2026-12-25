using System.Buffers;
using System.Numerics;
using AddonToolkit.BaseTypes;

namespace AddonToolkit.Nodes;

/// <summary>
///     支持水平/垂直方向、两遍权重分配、主轴分布、交叉轴对齐、自动折行与可选分隔线的弹性布局容器。
/// </summary>
public partial class FlexLayoutNode : LayoutNode
{
    private readonly List<FlexItemEntry> items      = [];
    private readonly List<NodeBase>      separators = [];

    /// <inheritdoc />
    protected override int ItemCount => items.Count;

    /// <summary>
    ///     获取或设置排列主轴方向，默认为垂直方向。
    /// </summary>
    public LayoutOrientation Orientation
    {
        get;
        set
        {
            if (field == value)
                return;

            CancelDragReorderIfActive();
            field = value;
            RequestLayout();
        }
    } = LayoutOrientation.Vertical;

    /// <summary>
    ///     获取或设置是否反转子节点的排列顺序。
    /// </summary>
    public bool Reverse
    {
        get;
        set
        {
            if (field == value)
                return;

            CancelDragReorderIfActive();
            field = value;
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置子节点沿主轴的分布方式。
    /// </summary>
    public LayoutJustify Justify
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = LayoutJustify.Start;

    /// <summary>
    ///     获取或设置子节点沿交叉轴的默认对齐方式。
    /// </summary>
    public LayoutAlignment CrossAlign
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = LayoutAlignment.Start;

    /// <summary>
    ///     获取或设置同一行内相邻节点之间的主轴间距。
    /// </summary>
    public float ItemSpacing
    {
        get;
        set
        {
            if (field.Equals(value))
                return;

            field = value;
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置开启折行后相邻行之间的交叉轴间距。
    /// </summary>
    public float LineSpacing
    {
        get;
        set
        {
            if (field.Equals(value))
                return;

            field = value;
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置主轴空间不足时是否自动折行。
    /// </summary>
    public bool Wrap
    {
        get;
        set
        {
            if (field == value)
                return;

            CancelDragReorderIfActive();
            field = value;
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置相邻可见项之间分隔节点的创建工厂；为空时不生成分隔线。
    /// </summary>
    public Func<NodeBase>? SeparatorFactory
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            DisposeSeparators();
            RequestLayout();
        }
    }

    /// <summary>
    ///     获取或设置是否显示分隔节点（需同时配置 <see cref="SeparatorFactory" />）。
    /// </summary>
    public bool ShowSeparators
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            RequestLayout();
        }
    } = true;

    /// <summary>
    ///     快速创建水平排列的弹性布局容器。
    /// </summary>
    public static FlexLayoutNode Row() =>
        new()
        {
            Orientation = LayoutOrientation.Horizontal
        };

    /// <summary>
    ///     快速创建垂直排列的弹性布局容器。
    /// </summary>
    public static FlexLayoutNode Column() =>
        new()
        {
            Orientation = LayoutOrientation.Vertical
        };

    /// <summary>
    ///     添加一个固定像素尺寸的空白占位节点。
    /// </summary>
    public ResNode AddSpacer(float size = 0)
    {
        var spacer = new ResNode
        {
            Size = new Vector2(size, size)
        };

        AddNode(spacer);
        return spacer;
    }

    /// <summary>
    ///     添加一个沿主轴按权重拉伸的弹性空白占位节点，用于推动两侧元素分离。
    /// </summary>
    public ResNode AddFlexibleSpacer(float weight = 1)
    {
        var spacer = new ResNode();
        var options = Orientation is LayoutOrientation.Horizontal ?
                          new LayoutItemOptions
                          {
                              Width = LayoutLength.Weight(weight)
                          } :
                          new LayoutItemOptions
                          {
                              Height = LayoutLength.Weight(weight)
                          };

        AddNode(spacer, options);
        return spacer;
    }

    /// <inheritdoc />
    protected override void RecalculateLayoutCore()
    {
        var isHorizontal    = Orientation is LayoutOrientation.Horizontal;
        var containerWidth  = MathF.Max(0, Width  - Padding.HorizontalTotal);
        var containerHeight = MathF.Max(0, Height - Padding.VerticalTotal);
        var availableMain = isHorizontal ?
                                containerWidth :
                                containerHeight;
        var availableCross = isHorizontal ?
                                 containerHeight :
                                 containerWidth;
        var autoSizeMain = isHorizontal ?
                               AutoSize.HasFlag(LayoutAutoSize.Width) :
                               AutoSize.HasFlag(LayoutAutoSize.Height);
        var autoSizeCross = isHorizontal ?
                                AutoSize.HasFlag(LayoutAutoSize.Height) :
                                AutoSize.HasFlag(LayoutAutoSize.Width);

        var totalCount = items.Count;

        if (totalCount is 0)
        {
            SyncSeparators(0, false);
            ApplyAutoSize(0, 0);
            return;
        }

        var activeIndices = ArrayPool<int>.Shared.Rent(totalCount);

        try
        {
            var activeCount = CollectActiveIndices(activeIndices);

            if (activeCount is 0)
            {
                SyncSeparators(0, false);
                ApplyAutoSize(0, 0);
                return;
            }

            var useSeparators = !Wrap                        &&
                                ShowSeparators               &&
                                SeparatorFactory is not null &&
                                activeCount > 1;
            SyncSeparators
            (
                useSeparators ?
                    activeCount - 1 :
                    0,
                useSeparators
            );

            var lines = BuildLines(activeIndices, activeCount, isHorizontal, availableMain, autoSizeMain);

            var totalCross  = 0f;
            var maxLineMain = 0f;
            var needSecond  = false;
            var crossCursor = isHorizontal ?
                                  Padding.Top :
                                  Padding.Left;

            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                var line = lines[lineIndex];
                var lineResult = LayoutLine
                (
                    activeIndices,
                    line.Start,
                    line.Count,
                    isHorizontal,
                    availableMain,
                    availableCross,
                    autoSizeMain,
                    autoSizeCross,
                    lines.Count > 1,
                    crossCursor,
                    useSeparators
                );

                maxLineMain =  MathF.Max(maxLineMain, lineResult.UsedMain);
                totalCross  += lineResult.LineCross;
                crossCursor += lineResult.LineCross;

                if (lineIndex < lines.Count - 1)
                {
                    totalCross  += LineSpacing;
                    crossCursor += LineSpacing;
                }

                if (lineResult.ExtraSizeChanged)
                    needSecond = true;
            }

            if (isHorizontal)
                ApplyAutoSize(maxLineMain, totalCross);
            else
                ApplyAutoSize(totalCross, maxLineMain);

            if (needSecond)
                RequestSecondPass();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(activeIndices);
        }
    }

    /// <inheritdoc />
    protected override NodeBase GetItemNodeAt(int index) =>
        items[index].Node;

    /// <inheritdoc />
    protected override LayoutItemOptions GetItemOptionsAt(int index) =>
        items[index].Options;

    /// <inheritdoc />
    protected override void SetItemOptionsAt(int index, LayoutItemOptions options) =>
        items[index] = items[index] with
        {
            Options = options
        };

    /// <inheritdoc />
    protected override int IndexOfItem(NodeBase node)
    {
        for (var i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i].Node, node))
                return i;

        return -1;
    }

    /// <inheritdoc />
    protected override void InsertItemAt(int index, NodeBase node, LayoutItemOptions options)
    {
        CancelDragReorderIfActive();
        items.Insert(index, new FlexItemEntry(node, options));

        if (dragReorder is { Enabled: true })
            AttachDragHandler(node);
    }

    /// <inheritdoc />
    protected override void RemoveItemAt(int index)
    {
        CancelDragReorderIfActive();
        DetachDragHandler(items[index].Node);
        items.RemoveAt(index);
    }

    /// <inheritdoc />
    protected override void ReorderItems(int[] oldIndexOrder)
    {
        CancelDragReorderIfActive();
        var reordered = new List<FlexItemEntry>(oldIndexOrder.Length);

        foreach (var oldIndex in oldIndexOrder)
            reordered.Add(items[oldIndex]);

        items.Clear();
        items.AddRange(reordered);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing, bool isNativeDestructor)
    {
        if (disposing &&
            !isNativeDestructor)
        {
            DisposeDragReorder();
            DisposeSeparators();
        }

        base.Dispose(disposing, isNativeDestructor);
    }

    private int CollectActiveIndices(int[] buffer)
    {
        var count = 0;

        if (Reverse)
        {
            for (var i = items.Count - 1; i >= 0; i--)
                if (IsParticipatedChild(i))
                    buffer[count++] = i;
        }
        else
        {
            for (var i = 0; i < items.Count; i++)
                if (IsParticipatedChild(i))
                    buffer[count++] = i;
        }

        return count;
    }

    private List<FlexLine> BuildLines
    (
        int[] activeIndices,
        int   activeCount,
        bool  isHorizontal,
        float availableMain,
        bool  autoSizeMain
    )
    {
        var lines = new List<FlexLine>(1);

        if (!Wrap        ||
            autoSizeMain ||
            availableMain <= 0)
        {
            lines.Add(new FlexLine(0, activeCount));
            return lines;
        }

        var lineStart = 0;
        var lineMain  = 0f;

        for (var i = 0; i < activeCount; i++)
        {
            var childIndex = activeIndices[i];
            var (node, options) = items[childIndex];
            var itemSpan = EstimateItemMainSpan(node, options, isHorizontal, availableMain);
            var step = i == lineStart ?
                           itemSpan :
                           ItemSpacing + itemSpan;

            if (i               > lineStart &&
                lineMain + step > availableMain)
            {
                lines.Add(new FlexLine(lineStart, i - lineStart));
                lineStart = i;
                lineMain  = itemSpan;
            }
            else
                lineMain += step;
        }

        if (lineStart < activeCount)
            lines.Add(new FlexLine(lineStart, activeCount - lineStart));

        return lines;
    }

    private LineLayoutResult LayoutLine
    (
        int[] activeIndices,
        int   lineStart,
        int   lineCount,
        bool  isHorizontal,
        float availableMain,
        float availableCross,
        bool  autoSizeMain,
        bool  autoSizeCross,
        bool  isMultiLine,
        float crossStart,
        bool  useSeparators
    )
    {
        var mainSizes   = ArrayPool<float>.Shared.Rent(lineCount);
        var isWeightArr = ArrayPool<bool>.Shared.Rent(lineCount);
        var frozen      = ArrayPool<bool>.Shared.Rent(lineCount);

        try
        {
            var fixedMainTotal = 0f;
            var totalWeight    = 0f;
            var weightCount    = 0;

            for (var i = 0; i < lineCount; i++)
            {
                var childIndex = activeIndices[lineStart + i];
                var (node, options) = items[childIndex];
                var mainLength = isHorizontal ?
                                     options.Width :
                                     options.Height;
                var marginMain = isHorizontal ?
                                     options.Margin.HorizontalTotal :
                                     options.Margin.VerticalTotal;

                fixedMainTotal += marginMain;

                if (mainLength.IsWeight &&
                    !autoSizeMain)
                {
                    isWeightArr[i] =  true;
                    frozen[i]      =  false;
                    mainSizes[i]   =  0;
                    totalWeight    += mainLength.Value;
                    weightCount++;
                }
                else
                {
                    isWeightArr[i] = false;
                    frozen[i]      = true;

                    var rawMain = ResolveNonWeightSize(node, options, mainLength, availableMain, isHorizontal);
                    mainSizes[i]   =  rawMain;
                    fixedMainTotal += rawMain;
                }
            }

            var separatorMainTotal = 0f;

            if (useSeparators)
            {
                for (var s = 0; s < lineCount - 1; s++)
                {
                    var sep = separators[s];
                    separatorMainTotal += isHorizontal ?
                                              GetEffectiveWidth(sep) :
                                              GetEffectiveHeight(sep);
                }

                fixedMainTotal += separatorMainTotal + ((lineCount - 1) * ItemSpacing * 2f);
            }
            else if (lineCount > 1)
                fixedMainTotal += (lineCount - 1) * ItemSpacing;

            var remainingMain = MathF.Max(0, availableMain - fixedMainTotal);

            if (weightCount > 0 &&
                totalWeight > 0)
            {
                DistributeWeightedMainSizes
                (
                    activeIndices,
                    lineStart,
                    lineCount,
                    isHorizontal,
                    remainingMain,
                    mainSizes,
                    isWeightArr,
                    frozen
                );
            }

            var usedMain = fixedMainTotal;

            for (var i = 0; i < lineCount; i++)
                if (isWeightArr[i])
                    usedMain += mainSizes[i];

            var lineCross = MeasureLineCross
            (
                activeIndices,
                lineStart,
                lineCount,
                isHorizontal,
                availableCross,
                autoSizeCross || isMultiLine
            );

            var mainPaddingStart = isHorizontal ?
                                       Padding.Left :
                                       Padding.Top;
            var freeMain = autoSizeMain ?
                               0f :
                               MathF.Max(0, availableMain - usedMain);
            var mainStartOffset = 0f;
            var extraGap        = 0f;

            if (freeMain > 0 &&
                !useSeparators)
            {
                switch (Justify)
                {
                    case LayoutJustify.Center:
                        mainStartOffset = freeMain * 0.5f;
                        break;

                    case LayoutJustify.End:
                        mainStartOffset = freeMain;
                        break;

                    case LayoutJustify.SpaceBetween when lineCount > 1:
                        extraGap = freeMain / (lineCount - 1);
                        break;

                    case LayoutJustify.SpaceAround:
                        extraGap        = freeMain / lineCount;
                        mainStartOffset = extraGap * 0.5f;
                        break;

                    case LayoutJustify.SpaceEvenly:
                        extraGap        = freeMain / (lineCount + 1);
                        mainStartOffset = extraGap;
                        break;
                }
            }

            var mainCursor       = mainPaddingStart + mainStartOffset;
            var extraSizeChanged = false;

            for (var i = 0; i < lineCount; i++)
            {
                var childIndex = activeIndices[lineStart + i];
                var (node, options) = items[childIndex];
                var mainLength = isHorizontal ?
                                     options.Width :
                                     options.Height;
                var crossLength = isHorizontal ?
                                      options.Height :
                                      options.Width;
                var mainMarginStart = isHorizontal ?
                                          options.Margin.Left :
                                          options.Margin.Top;
                var mainMarginEnd = isHorizontal ?
                                        options.Margin.Right :
                                        options.Margin.Bottom;
                var crossMarginStart = isHorizontal ?
                                           options.Margin.Top :
                                           options.Margin.Left;
                var crossMarginEnd = isHorizontal ?
                                         options.Margin.Bottom :
                                         options.Margin.Right;
                var crossAlign = (isHorizontal ?
                                      options.VerticalAlign :
                                      options.HorizontalAlign) ??
                                 CrossAlign;

                var itemMainStart = MathF.Round(mainCursor   + mainMarginStart);
                var itemMainEnd   = MathF.Round(mainCursor   + mainMarginStart + mainSizes[i]);
                var itemMainSize  = MathF.Max(0, itemMainEnd - itemMainStart);

                var applyMain = !mainLength.IsAuto ||
                                (isHorizontal ?
                                     options.MinWidth  > 0 || options.MaxWidth is not null :
                                     options.MinHeight > 0 || options.MaxHeight is not null);

                var   crossAvailableForItem = MathF.Max(0, lineCross - crossMarginStart - crossMarginEnd);
                bool  applyCross;
                float itemCrossSize;

                if (crossLength.IsFixed)
                {
                    itemCrossSize = ClampAxis(options, crossLength.Value, !isHorizontal);
                    applyCross    = true;
                }
                else if (crossLength.IsPercent)
                {
                    itemCrossSize = ClampAxis(options, lineCross * crossLength.Value, !isHorizontal);
                    applyCross    = true;
                }
                else if (crossLength.IsWeight ||
                         crossAlign is LayoutAlignment.Stretch)
                {
                    itemCrossSize = ClampAxis(options, crossAvailableForItem, !isHorizontal);
                    applyCross    = true;
                }
                else
                {
                    var naturalCross = isHorizontal ?
                                           GetEffectiveHeight(node) :
                                           GetEffectiveWidth(node);
                    itemCrossSize = ClampAxis(options, naturalCross, !isHorizontal);
                    applyCross    = !itemCrossSize.Equals(naturalCross);
                }

                var crossOffset  = AlignOffset(crossAlign, lineCross, itemCrossSize, crossMarginStart, crossMarginEnd);
                var itemCrossPos = MathF.Round(crossStart + crossOffset);

                var finalX = (isHorizontal ?
                                  itemMainStart :
                                  itemCrossPos) +
                             options.Offset.X;
                var finalY = (isHorizontal ?
                                  itemCrossPos :
                                  itemMainStart) +
                             options.Offset.Y;
                var finalW = isHorizontal ?
                                 itemMainSize :
                                 itemCrossSize;
                var finalH = isHorizontal ?
                                 itemCrossSize :
                                 itemMainSize;

                if (ApplyChildBounds
                    (
                        node,
                        finalX,
                        finalY,
                        finalW,
                        finalH,
                        isHorizontal ?
                            applyMain :
                            applyCross,
                        isHorizontal ?
                            applyCross :
                            applyMain
                    ))
                    extraSizeChanged = true;

                mainCursor += mainMarginStart + mainSizes[i] + mainMarginEnd;

                if (i >= lineCount - 1)
                    continue;

                if (useSeparators)
                {
                    mainCursor += ItemSpacing;

                    var separator = separators[i];
                    var sepMainSize = isHorizontal ?
                                          GetEffectiveWidth(separator) :
                                          GetEffectiveHeight(separator);
                    var sepX = isHorizontal ?
                                   MathF.Round(mainCursor) :
                                   MathF.Round(crossStart);
                    var sepY = isHorizontal ?
                                   MathF.Round(crossStart) :
                                   MathF.Round(mainCursor);
                    var sepW = isHorizontal ?
                                   sepMainSize :
                                   lineCross;
                    var sepH = isHorizontal ?
                                   lineCross :
                                   sepMainSize;

                    ApplyChildBounds(separator, sepX, sepY, sepW, sepH, !isHorizontal, isHorizontal);
                    mainCursor += sepMainSize + ItemSpacing;
                }
                else
                    mainCursor += ItemSpacing + extraGap;
            }

            return new LineLayoutResult(usedMain, lineCross, extraSizeChanged);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(mainSizes);
            ArrayPool<bool>.Shared.Return(isWeightArr);
            ArrayPool<bool>.Shared.Return(frozen);
        }
    }

    private void DistributeWeightedMainSizes
    (
        int[]   activeIndices,
        int     lineStart,
        int     lineCount,
        bool    isHorizontal,
        float   remainingMain,
        float[] mainSizes,
        bool[]  isWeightArr,
        bool[]  frozen
    )
    {
        var remaining = remainingMain;

        for (var iteration = 0; iteration < lineCount; iteration++)
        {
            var activeWeight = 0f;

            for (var i = 0; i < lineCount; i++)
            {
                if (!isWeightArr[i] ||
                    frozen[i])
                    continue;

                var options = items[activeIndices[lineStart + i]].Options;
                var mainLength = isHorizontal ?
                                     options.Width :
                                     options.Height;
                activeWeight += mainLength.Value;
            }

            if (activeWeight <= 0)
                break;

            var anyFrozen = false;

            for (var i = 0; i < lineCount; i++)
            {
                if (!isWeightArr[i] ||
                    frozen[i])
                    continue;

                var options = items[activeIndices[lineStart + i]].Options;
                var mainLength = isHorizontal ?
                                     options.Width :
                                     options.Height;
                var proposed = remaining * (mainLength.Value / activeWeight);
                var clamped  = ClampAxis(options, proposed, isHorizontal);

                if (MathF.Abs(clamped - proposed) > CLAMP_EPSILON)
                {
                    mainSizes[i] = clamped;
                    frozen[i]    = true;
                    remaining    = MathF.Max(0, remaining - clamped);
                    anyFrozen    = true;
                }
                else
                    mainSizes[i] = proposed;
            }

            if (!anyFrozen)
                break;
        }
    }

    private float MeasureLineCross
    (
        int[] activeIndices,
        int   lineStart,
        int   lineCount,
        bool  isHorizontal,
        float availableCross,
        bool  fitCrossToLine
    )
    {
        if (!fitCrossToLine)
            return availableCross;

        var maxCross = 0f;

        for (var i = 0; i < lineCount; i++)
        {
            var childIndex = activeIndices[lineStart + i];
            var (node, options) = items[childIndex];
            var crossLength = isHorizontal ?
                                  options.Height :
                                  options.Width;
            var crossMargin = isHorizontal ?
                                  options.Margin.VerticalTotal :
                                  options.Margin.HorizontalTotal;

            var itemCross = crossLength.Unit switch
            {
                LayoutLengthUnit.Fixed   => ClampAxis(options, crossLength.Value,                  !isHorizontal),
                LayoutLengthUnit.Percent => ClampAxis(options, availableCross * crossLength.Value, !isHorizontal),
                _ => ClampAxis
                (
                    options,
                    isHorizontal ?
                        GetEffectiveHeight(node) :
                        GetEffectiveWidth(node),
                    !isHorizontal
                )
            };

            maxCross = MathF.Max(maxCross, itemCross + crossMargin);
        }

        return maxCross;
    }

    private static float EstimateItemMainSpan
    (
        NodeBase          node,
        LayoutItemOptions options,
        bool              isHorizontal,
        float             availableMain
    )
    {
        var mainLength = isHorizontal ?
                             options.Width :
                             options.Height;
        var marginMain = isHorizontal ?
                             options.Margin.HorizontalTotal :
                             options.Margin.VerticalTotal;

        if (mainLength.IsWeight)
        {
            var minMain = isHorizontal ?
                              options.MinWidth :
                              options.MinHeight;
            return minMain + marginMain;
        }

        return ResolveNonWeightSize(node, options, mainLength, availableMain, isHorizontal) + marginMain;
    }

    private static float ResolveNonWeightSize
    (
        NodeBase          node,
        LayoutItemOptions options,
        LayoutLength      length,
        float             available,
        bool              isWidth
    )
    {
        var raw = length.Unit switch
        {
            LayoutLengthUnit.Fixed   => length.Value,
            LayoutLengthUnit.Percent => available * length.Value,
            _ => isWidth ?
                     GetEffectiveWidth(node) :
                     GetEffectiveHeight(node)
        };

        return ClampAxis(options, raw, isWidth);
    }

    private static float ClampAxis(LayoutItemOptions options, float value, bool isWidth) =>
        isWidth ?
            options.ClampWidth(value) :
            options.ClampHeight(value);

    private void SyncSeparators(int requiredCount, bool visible)
    {
        while (separators.Count < requiredCount &&
               SeparatorFactory is not null)
        {
            var separator = SeparatorFactory();
            separator.AttachNode(this);
            separators.Add(separator);
        }

        while (separators.Count > requiredCount)
        {
            var last = separators[^1];
            separators.RemoveAt(separators.Count - 1);

            if (!last.IsDisposed)
                last.Dispose();
        }

        foreach (var separator in separators)
            separator.IsVisible = visible;
    }

    private void DisposeSeparators()
    {
        for (var i = separators.Count - 1; i >= 0; i--)
        {
            var separator = separators[i];

            if (!separator.IsDisposed)
                separator.Dispose();
        }

        separators.Clear();
    }

    private readonly record struct FlexItemEntry
    (
        NodeBase          Node,
        LayoutItemOptions Options
    );

    private readonly record struct FlexLine
    (
        int Start,
        int Count
    );

    private readonly record struct LineLayoutResult
    (
        float UsedMain,
        float LineCross,
        bool  ExtraSizeChanged
    );

    #region 常量

    private const float CLAMP_EPSILON = 0.01f;

    #endregion
}
