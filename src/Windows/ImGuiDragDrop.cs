using System;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using StockMate.Rules;

namespace StockMate.Windows;

internal static class ImGuiDragDrop
{
    private const string SourcePayloadId = "STOCKMATE_SOURCE";
    private const string RetainerPayloadId = "STOCKMATE_RETAINER";
    private const string OrgRulePayloadId = "STOCKMATE_ORGRULE";

    public static unsafe void SetSourcePayload(AcquisitionSourceType type)
    {
        var value = (int)type;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
        ImGui.SetDragDropPayload(SourcePayloadId, bytes, (ImGuiCond)0);
    }

    public static unsafe bool TryAcceptSourcePayload(
        out AcquisitionSourceType type,
        ImGuiDragDropFlags flags = ImGuiDragDropFlags.None)
    {
        var payload = ImGui.AcceptDragDropPayload(SourcePayloadId, flags);
        if (!payload.IsNull && payload.DataSize == sizeof(int) && payload.Data is not null)
        {
            type = (AcquisitionSourceType)(*(int*)payload.Data);
            if (Enum.IsDefined(type))
            {
                return true;
            }
        }

        type = default;
        return false;
    }

    public static unsafe void SetRetainerPayload(string retainerKey)
    {
        if (string.IsNullOrEmpty(retainerKey))
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(retainerKey);
        ImGui.SetDragDropPayload(RetainerPayloadId, bytes, (ImGuiCond)0);
    }

    public static unsafe bool TryAcceptRetainerPayload(
        out string retainerKey,
        ImGuiDragDropFlags flags = ImGuiDragDropFlags.None)
    {
        var payload = ImGui.AcceptDragDropPayload(RetainerPayloadId, flags);
        if (!payload.IsNull && payload.DataSize > 0 && payload.Data is not null)
        {
            retainerKey = Encoding.UTF8.GetString((byte*)payload.Data, payload.DataSize);
            if (!string.IsNullOrEmpty(retainerKey))
            {
                return true;
            }
        }

        retainerKey = string.Empty;
        return false;
    }

    public static unsafe void SetOrgRulePayload(int ruleIndex)
    {
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref ruleIndex, 1));
        ImGui.SetDragDropPayload(OrgRulePayloadId, bytes, (ImGuiCond)0);
    }

    public static unsafe bool TryAcceptOrgRulePayload(
        out int ruleIndex,
        ImGuiDragDropFlags flags = ImGuiDragDropFlags.None)
    {
        var payload = ImGui.AcceptDragDropPayload(OrgRulePayloadId, flags);
        if (!payload.IsNull && payload.DataSize == sizeof(int) && payload.Data is not null)
        {
            ruleIndex = *(int*)payload.Data;
            if (ruleIndex >= 0)
            {
                return true;
            }
        }

        ruleIndex = -1;
        return false;
    }
}
