using System;
using System.Collections.Generic;

namespace StockMate.Automation;

public readonly record struct BellCandidate(int Index, float Distance, bool Targetable, bool InRange);

public enum BellPhase
{
    Idle = 0,
    Searching = 1,
    Opening = 2,
    Engaged = 3,
    Stopped = 4,
}

public sealed class BellSession
{
    private long deadline;
    private long cooldown;
    private long? clearAt;
    private ulong owner;
    private uint zone;

    public BellPhase Phase { get; private set; }
    public string Message { get; private set; } = string.Empty;
    public bool IsSearching => this.Phase == BellPhase.Searching;
    public bool IsPending => this.Phase is BellPhase.Searching or BellPhase.Opening;
    public bool IsCoolingDown(long nowMs) => nowMs < this.cooldown;

    public static bool IsBellName(string name, string localized = "")
    {
        var text = name.Trim();
        return text.Length > 0 && (text.Equals(localized, StringComparison.OrdinalIgnoreCase)
            || text is "雇员铃" or "雇员传唤铃" or "传唤铃" or "雇員鈴" or "雇員傳喚鈴" or "傳喚鈴" or "リテイナーベル"
            || text.Equals("Summoning Bell", StringComparison.OrdinalIgnoreCase));
    }

    public void Start(long nowMs, ulong player, uint territory)
    {
        if (this.IsPending)
        {
            return;
        }

        if (this.IsCoolingDown(nowMs) || player == 0 || territory == 0)
        {
            this.Stop(this.IsCoolingDown(nowMs) ? "刚刚尝试过打开传唤铃，请稍后再试。" : "请先登录角色并等待场景加载。");
            this.clearAt = nowMs + 5000;
            return;
        }

        this.owner = player;
        this.zone = territory;
        this.Phase = BellPhase.Searching;
        this.Message = "正在查找附近的传唤铃…";
        this.deadline = nowMs + 45000;
    }

    public void Stop(string reason = "")
    {
        this.clearAt = null;
        this.Phase = reason.Length == 0 ? BellPhase.Idle : BellPhase.Stopped;
        this.Message = reason;
    }

    // The returned index is valid only for the caller's current update.
    public int Step(long nowMs, ulong player, uint territory, bool engaged, string blocked, IEnumerable<BellCandidate> candidates)
    {
        if (this.IsPending && (player != this.owner || territory != this.zone))
        {
            return Abort("角色或地图已切换，已停止寻找传唤铃。");
        }

        if (engaged)
        {
            this.Phase = BellPhase.Engaged;
            this.Message = string.Empty;
            return -1;
        }

        if (this.Phase == BellPhase.Stopped && nowMs < (this.clearAt ??= nowMs + 5000))
        {
            return -1;
        }

        if (this.Phase is BellPhase.Engaged or BellPhase.Stopped)
        {
            this.Stop();
        }

        if (!this.IsPending)
        {
            return -1;
        }

        if (!string.IsNullOrEmpty(blocked))
        {
            return Abort(blocked);
        }

        if (nowMs >= this.deadline)
        {
            return Abort(this.IsSearching ? "45 秒内未找到可用的传唤铃，已停止寻找。" : "雇员列表未打开，请靠近传唤铃并确认没有遮挡后重试。");
        }

        if (!this.IsSearching)
        {
            return -1;
        }

        BellCandidate? nearest = null;
        BellCandidate? usable = null;
        foreach (var bell in candidates)
        {
            if (bell.Index < 0 || !float.IsFinite(bell.Distance) || bell.Distance < 0)
            {
                continue;
            }

            if (nearest == null || bell.Distance < nearest.Value.Distance)
            {
                nearest = bell;
            }

            if (bell.Targetable && bell.InRange && (usable == null || bell.Distance < usable.Value.Distance))
            {
                usable = bell;
            }
        }

        if (usable is { } hit)
        {
            this.Phase = BellPhase.Opening;
            this.deadline = this.cooldown = nowMs + 5000;
            this.Message = $"正在打开 {hit.Distance:F1} 米外的传唤铃，等待雇员列表显示……";
            return hit.Index;
        }

        var hint = nearest is { } near
            ? $"最近的传唤铃距你 {near.Distance:F1} 米，{(near.Targetable ? "请再靠近一些" : "暂时无法使用")}"
            : "附近未发现传唤铃";
        this.Message = $"{hint}。靠近后自动打开传唤铃，剩余 {(this.deadline - nowMs + 999) / 1000} 秒。";
        return -1;

        int Abort(string reason)
        {
            this.Stop(reason);
            this.clearAt = nowMs + 5000;
            return -1;
        }
    }
}
