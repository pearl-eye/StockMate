using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using StockMate.Inventory;
using CsAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;

namespace StockMate.Achievements;

/// <summary>
/// 共享角色成就状态读取与定位底座：
/// 统一管理成就位图自动/手动请求节流、完成状态查询与游戏内成就定位，
/// 同时服务「成就收藏柜」与「特殊武器」两个功能模块。
/// </summary>
public sealed class CharacterAchievementReader
{
    private const double AutoRequestRetrySeconds = 6.0d;
    private const int MaxAutoRequestAttempts = 3;

    private readonly InventoryScanService inventory;
    private readonly IPluginLog log;

    private string? lastCharacterKey;
    private DateTime lastRequestAttemptUtc = DateTime.MinValue;
    private int autoRequestAttempts;

    public CharacterAchievementReader(InventoryScanService inventory, IPluginLog log)
    {
        this.inventory = inventory;
        this.log = log;
    }

    /// <summary>是否已成功读取到当前角色的成就完成位图。</summary>
    public unsafe bool IsLoaded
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
    /// 检测是否切换角色；切换时重置自动请求计数并返回 true。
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
        return true;
    }

    /// <summary>
    /// 自动请求一次角色成就数据（最多尝试 3 次，每次间隔 6 秒）。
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
        if (achievement == null || achievement->IsLoaded())
        {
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

    /// <summary>查询指定成就是否已完成（成就数据未加载或 ID 无效时返回 false）。</summary>
    public unsafe bool IsComplete(uint achievementId)
    {
        if (achievementId == 0 || !this.inventory.IsLoggedIn)
        {
            return false;
        }

        var achievement = CsAchievement.Instance();
        return achievement != null && achievement->IsLoaded() && achievement->IsComplete((int)achievementId);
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
}
