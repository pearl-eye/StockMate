using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using StockMate.Rules;

namespace StockMate.Knowledge;

/// <summary>
/// 单个基础物品的材料归属信息与全部已识别的获取来源证据。
/// </summary>
public sealed class ItemKnowledgeProfile
{
    public uint ItemId { get; init; }

    public bool IsRecipeIngredient { get; init; }

    public bool IsMaterialInScope { get; init; }

    public bool IsCraftable { get; init; }

    public string? ExclusionReason { get; init; }

    public IReadOnlyList<AcquisitionEvidence> Evidences { get; init; } = [];

    public IReadOnlyList<AcquisitionSourceType> DistinctSources { get; init; } = [];

    public bool IsUnobtainable { get; init; }

    public string? PrimaryGreyHintTag { get; init; }

    public IReadOnlyList<string> SupplementalNotes { get; init; } = [];

    public MaterialUsageSummary Usage { get; init; } = MaterialUsageSummary.Empty;

    public string FormatVerdictTooltip(VerdictResult verdict)
    {
        var sb = new StringBuilder();

        if (!this.IsMaterialInScope && !string.IsNullOrEmpty(this.ExclusionReason))
        {
            sb.Append("材料范围：非制作材料（").Append(this.ExclusionReason).AppendLine("）");
        }
        else if (this.IsCraftable)
        {
            sb.AppendLine("材料范围：制作配方原料（可制作半成品）");
        }
        else
        {
            sb.AppendLine("材料范围：制作配方原料");
        }

        switch (verdict.Verdict)
        {
            case RuleVerdict.LowDifficulty:
                sb.Append("判定依据：命中低难度捷径 -> ")
                    .AppendLine(string.Join("、", verdict.LowShortcutHits.Select(RulePolicy.GetDisplayName)));
                break;

            case RuleVerdict.HighDifficulty:
                var scoreText = verdict.DifficultyScore?.ToString("0.##", CultureInfo.InvariantCulture) ?? "1";
                var easiest = string.Join("、", verdict.EasiestHighSources.Select(RulePolicy.GetDisplayName));
                sb.Append("判定依据：高难度加权（难度分 ").Append(scoreText).Append("，最易路线：").Append(easiest).AppendLine("）");
                break;

            default:
                if (this.DistinctSources.Count > 0)
                {
                    sb.AppendLine("判定依据：命中的高难度来源权重均设为 0（不参与判定），归入待人工确认。");
                }
                else if (this.IsCraftable)
                {
                    sb.AppendLine("判定依据：仅识别到制作配方（半成品），首版不递归展开配方，统一待人工确认。");
                }
                else
                {
                    sb.AppendLine("判定依据：未命中商店、采集/捕鱼、货币兑换或怪物掉落索引（可能来自副本、任务、潜水艇、分解或活动，待人工确认）。");
                }

                break;
        }

        if (this.Evidences.Count > 0)
        {
            sb.AppendLine("来源证据：");
            const int maxLines = 10;
            var shown = 0;
            foreach (var ev in this.Evidences)
            {
                if (shown >= maxLines)
                {
                    sb.Append("• ……另有 ").Append(this.Evidences.Count - shown).Append(" 条来源证据");
                    break;
                }

                sb.Append("• ").AppendLine(ev.FormatLine());
                shown++;
            }
        }

        return sb.ToString().TrimEnd();
    }
}
