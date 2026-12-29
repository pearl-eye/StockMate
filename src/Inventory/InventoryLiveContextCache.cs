using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace StockMate.Inventory;

/// <summary>
/// 单个雇员在游戏内存中的无分配原始指纹，用于跨帧零分配检测雇员列表、顺序、名称、可用性与物品数量变化。
/// 32 字节 UTF-8 名称完整保存在四个 64 位整数中，不存在哈希碰撞风险。
/// </summary>
internal readonly record struct LiveRetainerFingerprint(
    ulong RetainerId,
    int SortOrder,
    bool IsAvailable,
    int ExpectedItemCount,
    ulong Name0,
    ulong Name1,
    ulong Name2,
    ulong Name3)
{
    public static LiveRetainerFingerprint Create(
        ulong retainerId,
        int sortOrder,
        bool isAvailable,
        int expectedItemCount,
        ReadOnlySpan<byte> utf8NameBytes)
    {
        Span<byte> normalized = stackalloc byte[32];
        normalized.Clear();
        var len = utf8NameBytes.IndexOf((byte)0);
        if (len < 0)
        {
            len = utf8NameBytes.Length;
        }

        if (len > 32)
        {
            len = 32;
        }

        utf8NameBytes[..len].CopyTo(normalized);
        return new LiveRetainerFingerprint(
            retainerId,
            sortOrder,
            isAvailable,
            expectedItemCount,
            BinaryPrimitives.ReadUInt64LittleEndian(normalized[0..8]),
            BinaryPrimitives.ReadUInt64LittleEndian(normalized[8..16]),
            BinaryPrimitives.ReadUInt64LittleEndian(normalized[16..24]),
            BinaryPrimitives.ReadUInt64LittleEndian(normalized[24..32]));
    }
}

/// <summary>
/// 实时上下文探测接口，由主线程读取游戏内存或测试替身实现，不保存任何原生指针。
/// </summary>
internal interface IInventoryLiveProbe
{
    bool IsRetainerManagerReady();

    bool? TryGetPremiumSaddleBagAvailability();

    /// <summary>将按游戏内排序的雇员指纹写入 <paramref name="buffer"/>，返回有效雇员数量。</summary>
    int ReadRetainerFingerprints(Span<LiveRetainerFingerprint> buffer);

    /// <summary>仅在雇员指纹发生变化时读取该排序索引对应雇员的显示名称。</summary>
    string ReadRetainerName(int sortedSlotIndex, ulong retainerId);

    /// <summary>
    /// 指示最近一次 <see cref="ReadRetainerFingerprints"/> 是否读到了完整无残缺的雇员列表；
    /// 存在空槽位、缺失名称或截断时应返回 false，防止部分加载触发误判已解雇。
    /// </summary>
    bool LastRetainerReadWasComplete => true;
}

/// <summary>
/// 实时库存上下文复用缓存（纯 C#）：
/// - 同帧内未失效时直接返回同一份不可变 <see cref="InventoryLiveContext"/> 与排序后的雇员目标列表；
/// - 跨帧或失效后先读取当前原生状态与雇员原始指纹，所有字段完全一致时继续复用原有不可变对象，避免重复哈希、字符串解码与字典分配；
/// - 任一字段变化或显式强制刷新时立即重建并更新预计算签名。
/// </summary>
internal sealed class InventoryLiveContextCache
{
    public const int MaxRetainerSlots = 16;

    private static readonly IReadOnlyList<AutoScanRetainerTarget> EmptyTargets = Array.Empty<AutoScanRetainerTarget>();

    private readonly LiveRetainerFingerprint[] cachedFingerprints = new LiveRetainerFingerprint[MaxRetainerSlots];
    private int cachedFingerprintCount;
    private long frameToken = 1;
    private long cachedFrameToken;
    private bool invalidated = true;

    private DateTime cachedSessionStartUtc;
    private bool cachedRetainerListReady;
    private bool cachedRetainerListComplete;
    private bool? cachedPremiumSaddleBagAvailable;
    private InventoryLiveContext? cachedContext;
    private IReadOnlyList<AutoScanRetainerTarget> cachedTargets = EmptyTargets;

    public long SameFrameHits { get; private set; }

    public long FingerprintHits { get; private set; }

    public long FullRebuilds { get; private set; }

    public void BeginFrame() => this.frameToken++;

    public void Invalidate() => this.invalidated = true;

    public void Reset()
    {
        this.invalidated = true;
        this.cachedContext = null;
        this.cachedTargets = EmptyTargets;
        this.cachedFingerprintCount = 0;
        this.cachedFrameToken = 0;
        this.cachedSessionStartUtc = default;
        this.cachedRetainerListReady = false;
        this.cachedRetainerListComplete = false;
        this.cachedPremiumSaddleBagAvailable = null;
    }

    public InventoryLiveContext GetOrRefresh(
        DateTime sessionStartedAtUtc,
        IInventoryLiveProbe probe,
        out IReadOnlyList<AutoScanRetainerTarget> targets,
        bool forceRefresh = false)
    {
        if (!forceRefresh
            && !this.invalidated
            && this.cachedContext is not null
            && this.cachedFrameToken == this.frameToken
            && this.cachedSessionStartUtc == sessionStartedAtUtc)
        {
            this.SameFrameHits++;
            targets = this.cachedTargets;
            return this.cachedContext;
        }

        var retainerReady = probe.IsRetainerManagerReady();
        var premiumAvailable = probe.TryGetPremiumSaddleBagAvailability();
        Span<LiveRetainerFingerprint> liveFingerprints = stackalloc LiveRetainerFingerprint[MaxRetainerSlots];
        var count = retainerReady ? Math.Min(MaxRetainerSlots, probe.ReadRetainerFingerprints(liveFingerprints)) : 0;
        var retainerComplete = retainerReady && probe.LastRetainerReadWasComplete;

        if (!forceRefresh
            && this.cachedContext is not null
            && this.cachedSessionStartUtc == sessionStartedAtUtc
            && this.cachedRetainerListReady == retainerReady
            && this.cachedRetainerListComplete == retainerComplete
            && this.cachedPremiumSaddleBagAvailable == premiumAvailable
            && this.cachedFingerprintCount == count
            && liveFingerprints[..count].SequenceEqual(this.cachedFingerprints.AsSpan(0, count)))
        {
            this.FingerprintHits++;
            this.cachedFrameToken = this.frameToken;
            this.invalidated = false;
            targets = this.cachedTargets;
            return this.cachedContext;
        }

        this.FullRebuilds++;
        IReadOnlyDictionary<string, LiveRetainerState>? readOnlyRetainers = null;
        IReadOnlyList<AutoScanRetainerTarget> builtTargets = EmptyTargets;
        if (retainerReady)
        {
            var dict = new Dictionary<string, LiveRetainerState>(count, StringComparer.Ordinal);
            if (count > 0)
            {
                var targetArray = new AutoScanRetainerTarget[count];
                for (var i = 0; i < count; i++)
                {
                    var fp = liveFingerprints[i];
                    var key = InventoryKeys.AnonymizeId(fp.RetainerId);
                    var name = probe.ReadRetainerName(fp.SortOrder, fp.RetainerId);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        retainerComplete = false;
                        name = $"雇员 {key[..Math.Min(4, key.Length)]}";
                    }

                    // 排序槽位可能暂时重复指向同一名雇员，此时不能据此判断其他雇员已解雇。
                    if (!dict.TryAdd(key, new LiveRetainerState(key, name, fp.SortOrder, fp.IsAvailable, fp.ExpectedItemCount)))
                    {
                        retainerComplete = false;
                        continue;
                    }

                    targetArray[dict.Count - 1] = new AutoScanRetainerTarget(
                        fp.SortOrder,
                        fp.RetainerId,
                        key,
                        name,
                        fp.IsAvailable,
                        fp.ExpectedItemCount);
                }

                if (dict.Count != targetArray.Length)
                {
                    Array.Resize(ref targetArray, dict.Count);
                }

                builtTargets = Array.AsReadOnly(targetArray);
            }

            readOnlyRetainers = new ReadOnlyDictionary<string, LiveRetainerState>(dict);
        }

        var signature = ComputeSignatureFromSortedTargets(
            sessionStartedAtUtc,
            retainerReady,
            retainerComplete,
            premiumAvailable,
            builtTargets,
            readOnlyRetainers);

        var context = new InventoryLiveContext
        {
            SessionStartedAtUtc = sessionStartedAtUtc,
            RetainerListReady = retainerReady,
            RetainerListComplete = retainerComplete,
            LiveRetainers = readOnlyRetainers,
            PremiumSaddleBagAvailable = premiumAvailable,
            PrecomputedSignature = signature,
        };

        // 记录最终校验结果。名称读取失败时，即使下一帧原始指纹不变，也会重试读取。
        liveFingerprints[..count].CopyTo(this.cachedFingerprints);
        this.cachedFingerprintCount = count;
        this.cachedSessionStartUtc = sessionStartedAtUtc;
        this.cachedRetainerListReady = retainerReady;
        this.cachedRetainerListComplete = retainerComplete;
        this.cachedPremiumSaddleBagAvailable = premiumAvailable;
        this.cachedContext = context;
        this.cachedTargets = builtTargets;
        this.cachedFrameToken = this.frameToken;
        this.invalidated = false;
        targets = builtTargets;
        return context;
    }

    public static int ComputeSignature(InventoryLiveContext context)
    {
        if (context.PrecomputedSignature is { } cached)
        {
            return cached;
        }

        var hash = new HashCode();
        hash.Add(context.SessionStartedAtUtc);
        hash.Add(context.RetainerListReady);
        hash.Add(context.RetainerListComplete);
        hash.Add(context.PremiumSaddleBagAvailable);
        if (context.LiveRetainers is not null)
        {
            var count = context.LiveRetainers.Count;
            hash.Add(count);
            if (count == 1)
            {
                foreach (var r in context.LiveRetainers.Values)
                {
                    hash.Add(r.RetainerKey, StringComparer.Ordinal);
                    hash.Add(r.Name, StringComparer.Ordinal);
                    hash.Add(r.SortOrder);
                    hash.Add(r.IsAvailable);
                }
            }
            else if (count > 1)
            {
                var ordered = new LiveRetainerState[count];
                var idx = 0;
                foreach (var r in context.LiveRetainers.Values)
                {
                    ordered[idx++] = r;
                }

                Array.Sort(ordered, static (a, b) => a.SortOrder.CompareTo(b.SortOrder));
                for (var i = 0; i < ordered.Length; i++)
                {
                    var r = ordered[i];
                    hash.Add(r.RetainerKey, StringComparer.Ordinal);
                    hash.Add(r.Name, StringComparer.Ordinal);
                    hash.Add(r.SortOrder);
                    hash.Add(r.IsAvailable);
                }
            }
        }

        return hash.ToHashCode();
    }

    private static int ComputeSignatureFromSortedTargets(
        DateTime sessionStartedAtUtc,
        bool retainerListReady,
        bool retainerListComplete,
        bool? premiumSaddleBagAvailable,
        IReadOnlyList<AutoScanRetainerTarget> sortedTargets,
        IReadOnlyDictionary<string, LiveRetainerState>? liveRetainers)
    {
        var hash = new HashCode();
        hash.Add(sessionStartedAtUtc);
        hash.Add(retainerListReady);
        hash.Add(retainerListComplete);
        hash.Add(premiumSaddleBagAvailable);
        if (liveRetainers is not null)
        {
            hash.Add(liveRetainers.Count);
            // sortedTargets 已按游戏内 SortOrder 升序排列，无需 LINQ OrderBy。
            if (sortedTargets.Count == liveRetainers.Count)
            {
                for (var i = 0; i < sortedTargets.Count; i++)
                {
                    var r = sortedTargets[i];
                    hash.Add(r.RetainerKey, StringComparer.Ordinal);
                    hash.Add(r.Name, StringComparer.Ordinal);
                    hash.Add(r.SortOrder);
                    hash.Add(r.IsAvailable);
                }
            }
            else
            {
                // 极罕见的重复 RetainerKey 场景下按字典内容顺序计算，保证与通用签名一致。
                var states = new LiveRetainerState[liveRetainers.Count];
                var idx = 0;
                foreach (var state in liveRetainers.Values)
                {
                    states[idx++] = state;
                }

                Array.Sort(states, static (a, b) => a.SortOrder.CompareTo(b.SortOrder));
                for (var i = 0; i < states.Length; i++)
                {
                    var r = states[i];
                    hash.Add(r.RetainerKey, StringComparer.Ordinal);
                    hash.Add(r.Name, StringComparer.Ordinal);
                    hash.Add(r.SortOrder);
                    hash.Add(r.IsAvailable);
                }
            }
        }

        return hash.ToHashCode();
    }
}
