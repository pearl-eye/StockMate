using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using StockMate.Inventory;
using CsAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using ExcelAchievement = Lumina.Excel.Sheets.Achievement;

namespace StockMate.Achievements;

/// <summary>
/// 共享的角色成就状态读取与定位服务：
/// 统一管理成就位图的自动与手动请求节流、完成状态查询、按角色持久化缓存回退与游戏内成就定位，
/// 同时服务「成就收藏柜」与「特殊武器」两个功能模块。
/// </summary>
public sealed class CharacterAchievementReader
{
    public const int RewardBitmapOffset = 0x214;
    public const int RewardBitmapByteLength = 26;

    private const double AutoRequestRetrySeconds = 6.0d;
    private const double CacheSyncIntervalSeconds = 120.0d;
    private const int MaxAutoRequestAttempts = 3;

    private readonly InventoryScanService inventory;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;

    private uint[]? allAchievementIds;
    private string? lastCharacterKey;
    private DateTime lastRequestAttemptUtc = DateTime.MinValue;
    private DateTime lastCacheSyncUtc = DateTime.MinValue;
    private int autoRequestAttempts;

    private string? cachedSetCharacterKey;
    private DateTime cachedSetTimestamp;
    private HashSet<uint> cachedCompletedSet = [];
    private byte[] cachedRewardBitmap = [];

    public CharacterAchievementReader(InventoryScanService inventory, IDataManager dataManager, IPluginLog log)
    {
        this.inventory = inventory;
        this.dataManager = dataManager;
        this.log = log;
    }

    /// <summary>当前角色成就位图是否处于游戏实时加载状态。</summary>
    public unsafe bool IsLiveLoaded
    {
        get
        {
            if (!this.inventory.IsLoggedIn)
            {
                return false;
            }

            var achievement = CsAchievement.Instance();
            return achievement != null && achievement->IsLoaded();
        }
    }

    /// <summary>当前角色本地持久化成就快照的同步时间（UTC）；default 表示尚未同步过。</summary>
    public DateTime CachedAtUtc => this.inventory.CurrentSnapshot?.AchievementsScannedAtUtc ?? default;

    /// <summary>是否拥有可用的成就完成数据（实时加载或本地持久化缓存任一可用）。</summary>
    public bool IsLoaded => this.IsLiveLoaded || this.HasCachedAchievementData();

    /// <summary>是否正在等待服务器返回角色成就数据。</summary>
    public unsafe bool IsRequestPending
    {
        get
        {
            var achievement = CsAchievement.Instance();
            return achievement != null && achievement->State == CsAchievement.AchievementState.Requested;
        }
    }

    /// <summary>
    /// 检测是否切换角色；切换时重置请求与同步节流状态、清空内存成就缓存并返回 true。
    /// </summary>
    public bool SyncCharacterState()
    {
        var currentKey = this.inventory.IsLoggedIn ? this.inventory.ActiveCharacterKey : null;
        if (string.Equals(currentKey, this.lastCharacterKey, StringComparison.Ordinal))
        {
            return false;
        }

        this.lastCharacterKey = currentKey;
        this.autoRequestAttempts = 0;
        this.lastRequestAttemptUtc = DateTime.MinValue;
        this.lastCacheSyncUtc = DateTime.MinValue;
        this.cachedSetCharacterKey = null;
        this.cachedSetTimestamp = default;
        this.cachedCompletedSet = [];
        this.cachedRewardBitmap = [];
        return true;
    }

    /// <summary>
    /// 自动请求一次角色成就数据（最多尝试 3 次，每次间隔 6 秒）；实时已加载时自动同步到本地持久化缓存。
    /// </summary>
    public unsafe void EnsureRequested()
    {
        this.SyncCharacterState();
        if (!this.inventory.IsLoggedIn)
        {
            return;
        }

        var achievement = CsAchievement.Instance();
        if (achievement == null)
        {
            return;
        }

        if (achievement->IsLoaded())
        {
            this.autoRequestAttempts = 0;
            this.TrySyncLiveToSnapshot(DateTime.UtcNow, force: false);
            return;
        }

        if (achievement->State == CsAchievement.AchievementState.Requested
            || this.autoRequestAttempts >= MaxAutoRequestAttempts)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - this.lastRequestAttemptUtc).TotalSeconds < AutoRequestRetrySeconds)
        {
            return;
        }

        this.lastRequestAttemptUtc = now;
        this.autoRequestAttempts++;
        achievement->RequestCompletedAchievements();
        this.log.Information($"[StockMate] 已自动请求角色成就数据（第 {this.autoRequestAttempts} 次）。");
    }

    /// <summary>由玩家手动点击触发请求角色成就数据。</summary>
    public unsafe bool RequestManual()
    {
        this.SyncCharacterState();
        if (!this.inventory.IsLoggedIn)
        {
            return false;
        }

        var achievement = CsAchievement.Instance();
        if (achievement == null)
        {
            return false;
        }

        if (achievement->IsLoaded())
        {
            this.TrySyncLiveToSnapshot(DateTime.UtcNow, force: true);
            return false;
        }

        this.lastRequestAttemptUtc = DateTime.UtcNow;
        this.autoRequestAttempts = 0;
        if (achievement->State != CsAchievement.AchievementState.Requested)
        {
            achievement->RequestCompletedAchievements();
            this.log.Information("[StockMate] 已手动请求角色成就数据。");
        }

        return true;
    }

    /// <summary>若实时成就数据已加载，按节流周期同步持久化到当前角色的本地快照。</summary>
    public unsafe void TrySyncLiveToSnapshot(DateTime nowUtc, bool force = false)
    {
        this.SyncCharacterState();
        var snapshot = this.inventory.CurrentSnapshot;
        if (snapshot is null || !this.inventory.IsLoggedIn)
        {
            return;
        }

        var achievement = CsAchievement.Instance();
        if (achievement == null || !achievement->IsLoaded())
        {
            return;
        }

        if (!force
            && snapshot.AchievementsScannedAtUtc != default
            && (nowUtc - this.lastCacheSyncUtc).TotalSeconds < CacheSyncIntervalSeconds)
        {
            return;
        }

        var ids = this.EnsureAllAchievementIds();
        if (ids.Length == 0)
        {
            return;
        }

        var completed = new List<uint>(512);
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            if (achievement->IsComplete((int)id))
            {
                completed.Add(id);
            }
        }

        var bitmapSpan = new ReadOnlySpan<byte>((byte*)achievement + RewardBitmapOffset, RewardBitmapByteLength);
        var bitmapBase64 = Convert.ToBase64String(bitmapSpan);

        var sessionStart = this.inventory.SessionStartedAtUtc;
        var effectiveNow = nowUtc >= sessionStart ? nowUtc : sessionStart;
        var changed = snapshot.AchievementsScannedAtUtc == default
            || snapshot.AchievementsScannedAtUtc < sessionStart
            || force
            || !string.Equals(snapshot.AchievementRewardBitmapBase64, bitmapBase64, StringComparison.Ordinal)
            || !snapshot.CompletedAchievementIds.SequenceEqual(completed);

        this.lastCacheSyncUtc = effectiveNow;
        if (changed)
        {
            snapshot.CompletedAchievementIds = completed;
            snapshot.AchievementRewardBitmapBase64 = bitmapBase64;
            snapshot.AchievementsScannedAtUtc = effectiveNow;
            snapshot.UpdatedAtUtc = effectiveNow;
            this.inventory.MarkSnapshotModified(effectiveNow);
            this.RefreshMemoryCacheFromSnapshot(snapshot);
        }
    }

    /// <summary>计算当前成就状态（加载态、完成位图与奖励领取位图）的零分配签名，用于判断页面报告是否需要重新评估。</summary>
    public unsafe int ComputeStateSignature()
    {
        var hash = new HashCode();
        var loggedIn = this.inventory.IsLoggedIn;
        hash.Add(loggedIn);
        if (!loggedIn)
        {
            return hash.ToHashCode();
        }

        var achievement = CsAchievement.Instance();
        var isLive = achievement != null && achievement->IsLoaded();
        hash.Add(isLive);
        if (isLive)
        {
            hash.AddBytes(achievement->CompletedAchievements);
            hash.AddBytes(new ReadOnlySpan<byte>((byte*)achievement + RewardBitmapOffset, RewardBitmapByteLength));
        }
        else
        {
            var snapshot = this.inventory.CurrentSnapshot;
            hash.Add(snapshot?.CharacterKey, StringComparer.Ordinal);
            hash.Add(snapshot?.AchievementsScannedAtUtc ?? default);
            hash.Add(snapshot?.CompletedAchievementIds.Count ?? 0);
            hash.Add(snapshot?.AchievementRewardBitmapBase64, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <summary>查询指定成就是否已完成（实时优先，实时未加载时自动回退本地持久化快照）。</summary>
    public unsafe bool IsComplete(uint achievementId)
    {
        if (achievementId == 0 || !this.inventory.IsLoggedIn)
        {
            return false;
        }

        var achievement = CsAchievement.Instance();
        if (achievement != null && achievement->IsLoaded())
        {
            return achievement->IsComplete((int)achievementId);
        }

        if (this.EnsureMemoryCacheLoaded())
        {
            return this.cachedCompletedSet.Contains(achievementId);
        }

        return false;
    }

    /// <summary>读取 26 字节成就奖励领取位图（实时优先，实时未加载时回退本地持久化快照）。</summary>
    public unsafe bool TryGetRewardBitmap(out byte[] bitmap, out bool isLive)
    {
        bitmap = [];
        isLive = false;
        if (!this.inventory.IsLoggedIn)
        {
            return false;
        }

        var achievement = CsAchievement.Instance();
        if (achievement != null && achievement->IsLoaded())
        {
            var span = new ReadOnlySpan<byte>((byte*)achievement + RewardBitmapOffset, RewardBitmapByteLength);
            bitmap = span.ToArray();
            isLive = true;
            return true;
        }

        if (this.EnsureMemoryCacheLoaded() && this.cachedRewardBitmap.Length >= RewardBitmapByteLength)
        {
            bitmap = this.cachedRewardBitmap;
            return true;
        }

        return false;
    }

    /// <summary>打开游戏内成就界面。</summary>
    public unsafe bool OpenAchievementUi()
    {
        if (!this.inventory.IsLoggedIn)
        {
            return false;
        }

        var agent = AgentAchievement.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->Show();
        return true;
    }

    /// <summary>打开游戏内成就界面并直接定位到指定成就 ID。</summary>
    public unsafe bool OpenAchievementById(uint achievementId)
    {
        if (!this.inventory.IsLoggedIn || achievementId == 0)
        {
            return false;
        }

        var agent = AgentAchievement.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->OpenById(achievementId);
        return true;
    }

    private bool HasCachedAchievementData()
    {
        var snapshot = this.inventory.CurrentSnapshot;
        return this.inventory.IsLoggedIn
            && snapshot is not null
            && snapshot.AchievementsScannedAtUtc != default;
    }

    private bool EnsureMemoryCacheLoaded()
    {
        var snapshot = this.inventory.CurrentSnapshot;
        if (snapshot is null || snapshot.AchievementsScannedAtUtc == default)
        {
            return false;
        }

        if (!string.Equals(this.cachedSetCharacterKey, snapshot.CharacterKey, StringComparison.Ordinal)
            || this.cachedSetTimestamp != snapshot.AchievementsScannedAtUtc)
        {
            this.RefreshMemoryCacheFromSnapshot(snapshot);
        }

        return true;
    }

    private void RefreshMemoryCacheFromSnapshot(CharacterInventorySnapshot snapshot)
    {
        this.cachedSetCharacterKey = snapshot.CharacterKey;
        this.cachedSetTimestamp = snapshot.AchievementsScannedAtUtc;
        this.cachedCompletedSet = new HashSet<uint>(snapshot.CompletedAchievementIds);
        if (!string.IsNullOrWhiteSpace(snapshot.AchievementRewardBitmapBase64))
        {
            try
            {
                this.cachedRewardBitmap = Convert.FromBase64String(snapshot.AchievementRewardBitmapBase64);
            }
            catch (FormatException)
            {
                this.cachedRewardBitmap = [];
            }
        }
        else
        {
            this.cachedRewardBitmap = [];
        }
    }

    private uint[] EnsureAllAchievementIds()
    {
        if (this.allAchievementIds is not null)
        {
            return this.allAchievementIds;
        }

        try
        {
            var sheet = this.dataManager.GetExcelSheet<ExcelAchievement>();
            if (sheet is null)
            {
                return [];
            }

            var list = new List<uint>();
            foreach (var row in sheet)
            {
                if (row.RowId != 0)
                {
                    list.Add(row.RowId);
                }
            }

            list.Sort();
            this.allAchievementIds = list.ToArray();
            return this.allAchievementIds;
        }
        catch (Exception ex)
        {
            this.log.Debug(ex, "[StockMate] 读取 Achievement 表行号失败。");
            return [];
        }
    }
}
