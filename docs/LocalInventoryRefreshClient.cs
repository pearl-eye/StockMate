using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace StockMateExample;

// 可复制到自己的 Dalamud API 15 插件。调用方提供要查询的物品基础 ID 和随插件卸载取消的令牌。
public static class LocalInventoryRefreshClient
{
    public sealed record Counts(uint ItemId, int BagNq, int BagHq, int SaddleBagNq, int SaddleBagHq);

    private sealed record Start(bool Started, string RequestId, string Status, string Message);
    private sealed record Progress(string RequestId, string Status, bool IsRunning, string Step, string Message);
    private sealed record QueryResult(bool CharacterReady, Counts[] Items);

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static async Task<Counts[]> RefreshAsync(
        IDalamudPluginInterface pluginInterface, IFramework framework,
        uint[] itemIds, CancellationToken cancellationToken)
    {
        var start = pluginInterface.GetIpcSubscriber<string>("StockMate.StartLocalInventoryRefresh");
        var status = pluginInterface.GetIpcSubscriber<string, string>("StockMate.GetLocalInventoryRefreshStatus");
        var cancel = pluginInterface.GetIpcSubscriber<string, bool>("StockMate.CancelLocalInventoryRefresh");
        var query = pluginInterface.GetIpcSubscriber<uint[], string>("StockMate.QueryItems");
        if (!start.HasFunction || !status.HasFunction || !cancel.HasFunction || !query.HasFunction)
        {
            throw new InvalidOperationException("请加载支持主动刷新库存的 StockMate。");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        var accepted = await framework.RunOnTick(
            () => Read<Start>(start.InvokeFunc()), cancellationToken: token).ConfigureAwait(false);
        if (!accepted.Started)
        {
            throw new InvalidOperationException($"{accepted.Status} {accepted.Message}");
        }

        var id = accepted.RequestId;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var items = await framework.RunOnTick(() =>
                {
                    var progress = Read<Progress>(status.InvokeFunc(id));
                    if (progress.RequestId != id)
                    {
                        throw new InvalidOperationException("刷新请求编号不匹配。");
                    }

                    if (progress.IsRunning)
                    {
                        return null; // 可将 progress.Step 显示在自己的界面上。
                    }

                    if (progress.Status != "Ready")
                    {
                        throw new InvalidOperationException($"{progress.Status} {progress.Message}");
                    }

                    // 在收到 Ready 的同一帧查询，减少切换角色的机会。
                    var result = Read<QueryResult>(query.InvokeFunc(itemIds));
                    if (!result.CharacterReady)
                    {
                        throw new InvalidOperationException("当前角色尚未就绪。");
                    }

                    return result.Items;
                }, delay: TimeSpan.FromMilliseconds(200), cancellationToken: token).ConfigureAwait(false);
                if (items != null)
                {
                    return items;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!framework.IsFrameworkUnloading && cancel.HasFunction)
            {
                await framework.RunOnFrameworkThread(() => cancel.InvokeFunc(id)).ConfigureAwait(false);
            }

            throw;
        }
    }

    private static T Read<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("StockMate 返回了空结果。");
}
