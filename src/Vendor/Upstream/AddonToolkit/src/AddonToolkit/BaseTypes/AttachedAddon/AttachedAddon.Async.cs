using Dalamud.Plugin.Services;

namespace AddonToolkit.BaseTypes;

public abstract partial class AttachedAddon
{
    /// <summary>
    ///     在游戏主线程打开，并等待原生界面完成初始化，可被取消。
    /// </summary>
    public async Task OpenAsync
    (
        CancellationToken cancellationToken
    )
    {
        await IFramework.Instance().Run(Open, cancellationToken);
        await openCompletion.Task.WaitAsync(cancellationToken);
    }
}
