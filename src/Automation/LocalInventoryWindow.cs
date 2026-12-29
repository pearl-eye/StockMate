namespace StockMate.Automation;

internal readonly record struct InventoryWindow(nint Address, ushort Id, int TabIndex = -1, string? Layout = null)
{
    internal bool Matches(InventoryWindow other) =>
        this.Address == other.Address && this.Id == other.Id && this.Layout == other.Layout
        && (this.TabIndex < 0 || other.TabIndex < 0 || this.TabIndex == other.TabIndex);
}

internal readonly record struct InventoryWindowState(
    InventoryWindow Window, bool AgentActive, bool CanHide, bool Ready, bool MultipleVisible = false)
{
    internal bool Visible => this.Window != default || this.MultipleVisible;
    internal bool Open => this.Visible || this.AgentActive;
}

// 窗口和 Agent 可以在不同帧出现、消失。最初已有的窗口，或由玩家接管的窗口，均不发送 Hide。
internal sealed class LocalInventoryWindow(bool saddleBag, InventoryWindowState initial)
{
    private InventoryWindow observed = initial.Window;
    private bool borrowed = initial.Open;
    private bool owned;
    private bool agentSeen = initial.AgentActive;
    private bool released;
    private bool restoreSent;
    private bool tabSent;
    private InventoryWindow restored;

    internal bool HideSent { get; private set; }

    internal bool Changed { get; private set; }

    internal bool NeedsClose => this.owned && !this.released;

    internal bool Observe(InventoryWindowState state)
    {
        if (this.released || this.restoreSent)
        {
            return true;
        }

        if (state.Window == default)
        {
            if (!saddleBag && this.observed == default)
            {
                // 首次看到背包前，Agent 状态变化不代表玩家关闭了窗口。
                this.borrowed = !this.owned && state.Open;
                return true;
            }

            if (this.HideSent || (this.observed == default && (!this.agentSeen || state.AgentActive)))
            {
                this.agentSeen |= state.AgentActive;
                if (state.AgentActive && !this.owned)
                {
                    this.borrowed = true;
                }

                return true;
            }
        }
        else if (this.observed == default || this.observed.Matches(state.Window))
        {
            if (!this.owned)
            {
                this.borrowed = true;
            }

            if (this.observed == default || this.observed.TabIndex < 0)
            {
                this.observed = state.Window;
            }

            return true;
        }

        this.Changed = true;
        this.released = true;
        return false;
    }

    internal bool Show(ILocalInventoryRuntime game)
    {
        if (this.borrowed || this.owned || this.released)
        {
            return true;
        }

        this.owned = game.Show(saddleBag);
        if (this.owned)
        {
            // 若游戏同步创建窗口，在玩家下次可以操作之前记录其身份。
            this.Observe(game.GetWindow(saddleBag));
        }

        return this.owned;
    }

    internal bool MayOpen => !this.owned && !this.borrowed && !this.released;

    // 仅在刚才由本次请求收起鞍囊、且游戏同时收起了背包时调用。
    internal void ClosedWithSaddleBag()
    {
        if (this.NeedsClose)
        {
            // 背包可见性先消失时，仍要等待背包 Agent 退出。
            this.HideSent = true;
            return;
        }

        this.released = true;
        this.RestoreOriginal = initial.Open && this.observed != default && !this.Changed;
    }

    internal bool RestoreOriginal { get; private set; }

    internal bool RestorePlayerBag(ILocalInventoryRuntime game, InventoryWindowState state)
    {
        if (!this.restoreSent)
        {
            if (state.Open)
            {
                return false;
            }

            this.restoreSent = game.Show(false);
            this.Changed = !this.restoreSent;
            return false;
        }

        if (!state.Ready || state.Window == default)
        {
            return false;
        }

        if (state.Window.Layout != this.observed.Layout
            || (this.restored != default && !this.restored.Matches(state.Window with { TabIndex = -1 })))
        {
            this.Changed = true;
            return false;
        }

        if (this.observed.TabIndex < 0 || state.Window.TabIndex == this.observed.TabIndex)
        {
            return true;
        }

        if (!this.tabSent && state.CanHide)
        {
            this.restored = state.Window;
            this.tabSent = true;
            this.Changed = !game.RestoreTab(this.observed, state.Window);
        }

        return false;
    }

    internal bool Close(ILocalInventoryRuntime game, InventoryWindowState state)
    {
        if (!this.NeedsClose)
        {
            return true;
        }

        if (this.HideSent)
        {
            this.released = !state.Open;
            return this.released;
        }

        // 取消可能早于 Show 生效。等到本次窗口真正出现，再发送一次关闭指令。
        if (state.CanHide && state.Window != default && this.observed.Matches(state.Window) && !game.PendingOperations)
        {
            this.HideSent = true;
            if (!game.Hide(saddleBag))
            {
                this.Changed = true;
                this.released = true;
            }
        }

        return false;
    }
}
