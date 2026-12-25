using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 证据出处标识，用于在界面上透明展示结论依据的数据来源。
/// </summary>
public enum EvidenceOrigin
{
    GameTable = 0,
    BuiltInRulePack = 1,
    DropIndex = 2,
    ManualOverride = 3,
    ImportedPack = 4,
}

/// <summary>
/// 单条物品获取来源证据。
/// </summary>
public sealed record AcquisitionEvidence(
    AcquisitionSourceType SourceType,
    EvidenceOrigin Origin,
    string Detail,
    string? GateNote = null,
    uint? NpcBuyUnitPrice = null)
{
    public static string GetOriginLabel(EvidenceOrigin origin) => origin switch
    {
        EvidenceOrigin.GameTable => "常规获取",
        EvidenceOrigin.BuiltInRulePack => "玩法奖励",
        EvidenceOrigin.DropIndex => "已知掉落",
        EvidenceOrigin.ManualOverride => "个人设置",
        EvidenceOrigin.ImportedPack => "自定义来源",
        _ => "其他来源",
    };

    public string FormatLine()
    {
        var gate = string.IsNullOrWhiteSpace(this.GateNote) ? string.Empty : $"（{this.GateNote}）";
        var source = RulePolicy.GetDisplayName(this.SourceType);
        var label = this.Origin switch
        {
            EvidenceOrigin.GameTable or EvidenceOrigin.BuiltInRulePack => source,
            EvidenceOrigin.DropIndex => GetOriginLabel(this.Origin),
            _ => $"[{GetOriginLabel(this.Origin)}] {source}",
        };
        return $"{label}：{this.Detail}{gate}";
    }
}
