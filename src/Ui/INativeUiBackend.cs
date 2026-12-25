using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockMate.Ui;

/// <summary>
/// 隔离 src/NativeUi（AddonToolkit）的内部端口，仅负责传唤铃与制作笔记两个游戏附着侧边窗体。
/// </summary>
internal interface INativeUiBackend : IAsyncDisposable
{
    bool IsReady { get; }

    bool IsBellQuickBarVisible { get; }

    bool IsRecipeNoteVisible { get; }

    string? FailureReason { get; }

    Task<bool> TryInitializeAsync(CancellationToken cancellationToken);

    void SetActive(bool active);

    void ApplyStylePreset(NativeWindowStylePreset preset);
}
