using System;
using System.Collections.Generic;

namespace StockMate.Presentation;

/// <summary>
/// 判定 FFXIVClientStructs.Expansion 未解析地址中是否包含 AddonToolkit 强依赖的 Component.GUI 关键签名。
/// 仅当关键 GUI 签名缺失时才触发原生引擎自动降级回 ImGui，避免因无关游戏模块偏移变动误判。
/// </summary>
internal static class NativeSignatureHealth
{
    private const string GuiNamespacePrefix = "FFXIVClientStructs.Expansion.FFXIV.Component.GUI.";

    public static bool IsCriticalGuiAddress(string addressName)
        => !string.IsNullOrEmpty(addressName)
            && addressName.StartsWith(GuiNamespacePrefix, StringComparison.Ordinal);

    public static (IReadOnlyList<string> Critical, IReadOnlyList<string> NonCritical) Classify(
        IEnumerable<string>? unresolvedAddresses)
    {
        if (unresolvedAddresses is null)
        {
            return ([], []);
        }

        var critical = new List<string>();
        var nonCritical = new List<string>();
        foreach (var address in unresolvedAddresses)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                continue;
            }

            if (IsCriticalGuiAddress(address))
            {
                critical.Add(address);
            }
            else
            {
                nonCritical.Add(address);
            }
        }

        return (critical, nonCritical);
    }
}
