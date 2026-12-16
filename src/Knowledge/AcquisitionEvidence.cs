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
    string? GateNote = null)
{
    public static string GetOriginLabel(EvidenceOrigin origin) => origin switch
    {
        EvidenceOrigin.GameTable => "游戏表",
        EvidenceOrigin.BuiltInRulePack => "内置规则包",
        EvidenceOrigin.DropIndex => "掉落索引",
        EvidenceOrigin.ManualOverride => "人工覆盖",
        EvidenceOrigin.ImportedPack => "导入规则包",
        _ => "未知来源",
    };

    public string FormatLine()
    {
        var gate = string.IsNullOrWhiteSpace(this.GateNote) ? string.Empty : $"（{this.GateNote}）";
        return $"[{GetOriginLabel(this.Origin)}] {RulePolicy.GetDisplayName(this.SourceType)}：{this.Detail}{gate}";
    }
}
