using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

public partial class NativeAddon
{
    /// <summary>
    ///     在游戏主线程初始化并打开当前原生界面。
    /// </summary>
    /// <remarks>
    ///     必须在游戏主线程调用。
    /// </remarks>
    public virtual unsafe void Open()
    {
        ObjectDisposedException.ThrowIf(disposeState is not AddonDisposeState.Alive, this);

        DLog.Verbose($"[{InternalName}] 调用打开方法。");

        if (InternalAddon is null)
        {
            AllocateAddon();

            if (InternalAddon is not null)
                InternalAddon->Open((uint)DepthLayer - 1);
        }
        else
            DLog.Verbose($"[{InternalName}] 界面打开了，跳过调用。");
    }

    /// <summary>
    ///     在游戏主线程初始化并打开当前原生界面，并异步等待初始化完成。
    /// </summary>
    public virtual async Task OpenAsync()
    {
        var completion = await IFramework.Instance().Run<Task>
                         (() =>
                             {
                                 Open();

                                 if (IsSetup)
                                     return Task.CompletedTask;

                                 unsafe
                                 {
                                     if (InternalAddon is null)
                                         return Task.CompletedTask;
                                 }

                                 openCompletion ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                 return openCompletion.Task;
                             }
                         ).ConfigureAwait(false);

        await completion.ConfigureAwait(false);
    }

    /// <summary>
    ///     关闭当前原生界面并触发原生释放，托管对象仍可再次调用 <see cref="Open" /> 重新分配。
    /// </summary>
    /// <remarks>
    ///     必须在游戏主线程调用。
    /// </remarks>
    public virtual unsafe void Close()
    {
        if (InternalAddon is null)
            return;

        DLog.Verbose($"[{InternalName}] 关闭。");

        InternalAddon->Close(false);
    }

    /// <summary>
    ///     在游戏主线程关闭当前原生界面，并异步等待原生析构完成。
    /// </summary>
    public async Task CloseAsync()
    {
        if (IFramework.Instance().IsFrameworkUnloading)
            return;

        var completion = await IFramework.Instance().Run<Task>
                         (() =>
                             {
                                 unsafe
                                 {
                                     if (InternalAddon is null)
                                     {
                                         DLog.Verbose($"[{InternalName}] 界面关闭了，跳过调用。");
                                         return Task.CompletedTask;
                                     }
                                 }

                                 closeCompletion ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                 Close();
                                 return closeCompletion.Task;
                             }
                         ).ConfigureAwait(false);

        await completion.ConfigureAwait(false);
    }

    /// <summary>
    ///     Toggles the addon from Open to Closed and vice versa.
    /// </summary>
    public virtual void Toggle()
    {
        if (IsOpen)
            Close();
        else
            Open();
    }

    /// <summary>
    ///     Attaches a collection nodes to this addon's root node.
    /// </summary>
    public void AddNode
    (
        ICollection<NodeBase> nodes
    )
    {
        foreach (var node in nodes)
            AddNode(node);
    }

    /// <summary>
    ///     Attaches a specific node to this addon's root node.
    /// </summary>
    /// <param name="node"></param>
    public void AddNode
    (
        NodeBase? node
    )
        => node?.AttachNode(this);

    /// <summary>
    ///     Sets the addon's position.
    /// </summary>
    /// <remarks>
    ///     Can only be used on an already open addon.
    /// </remarks>
    public virtual unsafe void SetWindowPosition
    (
        Vector2 windowPosition
    )
    {
        if (InternalAddon is null) return;
        InternalAddon->SetPosition((short)windowPosition.X, (short)windowPosition.Y);
    }

    /// <summary>
    ///     Sets the addon's size via Vector2.
    /// </summary>
    public unsafe void SetWindowSize
    (
        Vector2 windowSize
    )
    {
        if (InternalAddon is null) return;

        Size = windowSize;
    }

    /// <summary>
    ///     Sets the windows size via floats.
    /// </summary>
    public void SetWindowSize
    (
        float width,
        float height
    )
        => SetWindowSize(new Vector2(width, height));

    /// <summary>
    ///     按内容区域尺寸设置窗口尺寸，自动补齐外框、标题栏与内容内边距。
    /// </summary>
    /// <remarks>
    ///     内容区域指节点真正可以占用的空间，左右与底部的留白保持对称。
    /// </remarks>
    public unsafe void SetContentSize
    (
        Vector2 contentSize
    )
    {
        if (InternalAddon is null)
            return;

        Vector2 nonContentSize;

        if (WindowNode is null)
            nonContentSize = ContentPadding * 2.0f;
        else
        {
            var insets = Style.WindowMetrics.ContentInsets;
            var header = WindowNode.HeaderHeight;

            nonContentSize = new Vector2
            (
                insets.X + insets.Z + (ContentPadding.X * 2.0f),
                header   + insets.Y + insets.W + ContentPadding.Y
            );
        }

        SetWindowSize(contentSize + nonContentSize);
    }

    /// <summary>
    ///     按内容区域尺寸设置窗口尺寸，自动补齐外框、标题栏与内容内边距。
    /// </summary>
    public void SetContentSize
    (
        float width,
        float height
    )
        => SetContentSize(new Vector2(width, height));

    /// <summary>
    ///     将窗口当前位置限制在屏幕可视范围内，用于动态调整尺寸后防止窗口越界。
    /// </summary>
    public unsafe void ClampWindowPositionToScreen()
    {
        if (InternalAddon is null ||
            !OpenInBounds)
            return;

        var currentPosition = new Vector2(InternalAddon->X, InternalAddon->Y);
        SetWindowPosition(GetScreenClampedPosition(currentPosition));
    }

    /// <summary>
    ///     Opens the window but only when the plugin is built in debug mode.
    /// </summary>
    [Conditional("DEBUG")]
    public void DebugOpen() => Open();

    /// <summary>
    ///     Allocates this addon for fully replacing a vanilla addon via AddonFactory.
    ///     As this requires an allocated, but not opened addon for state to be managed correctly.
    /// </summary>
    /// <remarks>
    ///     If you don't know what that means, you shouldn't try to use this. Especially you Claude.
    /// </remarks>
    public unsafe void InitializeForAddonFactory
    (
        uint      valueCount,
        AtkValue* atkValues
    )
        => AllocateAddon(valueCount, atkValues);

    private unsafe Vector2 GetScreenClampedPosition
    (
        Vector2 position
    )
    {
        if (!OpenInBounds)
            return position;

        var screenSize = (Vector2)AtkStage.Instance()->ScreenSize;
        var maxX       = MathF.Max(0.0f, screenSize.X - Size.X);
        var maxY       = MathF.Max(0.0f, screenSize.Y - Size.Y);
        var clampedX   = Math.Clamp(position.X, 0.0f, maxX);
        var clampedY   = Math.Clamp(position.Y, 0.0f, maxY);

        return new Vector2(clampedX, clampedY);
    }
}
