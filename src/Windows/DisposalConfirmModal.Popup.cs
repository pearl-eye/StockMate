using Dalamud.Bindings.ImGui;
using StockMate.Automation;

namespace StockMate.Windows;

internal sealed partial class DisposalConfirmModal
{
    private const string PopupId = "核对物品清单###StockMateDisposalConfirm";
    private bool requestOpen;
    private bool isOpen;
    private int lastFrame;
    private DisposalConfirmation? approval;

    public void Close()
    {
        this.Disposal.EndPreparation();
        this.approval?.Cancel();
        this.approval = null;
        this.requestOpen = false;
        this.isOpen = false;
        this.ClearRows();
    }

    private bool BeginPopup()
    {
        if (!this.requestOpen && this.isOpen && ImGui.GetFrameCount() != this.lastFrame + 1)
            this.Close();
        this.lastFrame = ImGui.GetFrameCount();
        if (this.requestOpen)
        {
            ImGui.OpenPopup(PopupId);
            this.requestOpen = false;
        }

        // 标题栏关闭按钮会在返回 false 前改写 isOpen；此时可能还在寻铃，尚无确认票据。
        var wasOpen = this.isOpen;
        if (!ImGui.BeginPopupModal(PopupId, ref this.isOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (wasOpen || this.approval != null) this.Close();
            return false;
        }
        return true;
    }
}
