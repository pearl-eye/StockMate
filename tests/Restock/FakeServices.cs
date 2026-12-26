using Dalamud.Game.ClientState.Conditions;

namespace Dalamud.Plugin.Services;

public sealed class IFramework
{
    public event Action<IFramework>? Update;
    internal void Tick() => this.Update?.Invoke(this);
}

public sealed class IGameGui;
public sealed class ICondition
{
    public HashSet<ConditionFlag> Flags { get; } = [ConditionFlag.OccupiedSummoningBell];
    public bool this[ConditionFlag flag] => this.Flags.Contains(flag);
}

public sealed class IClientState
{
    public bool IsLoggedIn { get; set; } = true;
}

public sealed class IPlayerState
{
    public bool IsLoaded => true;
    public ulong ContentId { get; set; } = 99;
}

public sealed class IChatGui
{
    public void Print(string message) { }
}

public sealed class IPluginLog
{
    public void Information(string message) { }
    public void Debug(string message) { }
    public void Warning(string message) { }
    public void Error(Exception exception, string message) => throw exception;
}
