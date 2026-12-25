using AddonToolkit.Services;

namespace AddonToolkit.Classes;

/// <summary>
///     表示一次原生界面事件注册的轻量句柄，释放时会自动注销关联的全部事件。
/// </summary>
public sealed class AtkEventHandle : IDisposable
{
    private int isDisposed;

    internal AtkEventHandle(uint[] paramKeys)
        => ParamKeys = paramKeys;

    internal uint[] ParamKeys { get; }

    /// <summary>
    ///     注销该句柄关联的全部原生界面事件；重复调用安全且幂等。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
            return;

        AtkEventManager.Instance().Unregister(this);
    }
}
