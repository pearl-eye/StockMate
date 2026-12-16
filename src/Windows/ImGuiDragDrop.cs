using System;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using StockMate.Rules;

namespace StockMate.Windows;

internal static class ImGuiDragDrop
{
    private const string SourcePayloadId = "STOCKMATE_SOURCE";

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
}
