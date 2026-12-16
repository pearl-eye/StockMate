using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StockMate.Windows;

/// <summary>
/// 工具与策略下的独立【指令】页：集中展示插件全部聊天栏命令并支持一键复制。
/// </summary>
internal sealed class CommandsView
{
    private string? lastCopiedCommand;
    private long lastCopiedAtTick;

    public void Draw()
    {
        UiFormat.DrawColoredText(UiFormat.ColorAccent, "指令列表");
        ImGui.Spacing();
        ImGui.TextWrapped("在游戏聊天栏输入以下指令可快速控制 StockMate 主窗口与规则策略；可点击右侧“复制”按钮直接复制到剪贴板。");
        ImGui.Spacing();

        if (!string.IsNullOrEmpty(this.lastCopiedCommand))
        {
            if (Environment.TickCount64 - this.lastCopiedAtTick < 3000)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"已复制到剪贴板：{this.lastCopiedCommand}");
                ImGui.Spacing();
            }
            else
            {
                this.lastCopiedCommand = null;
            }
        }

        var tableHeight = MathF.Max(140f, ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginTable(
                "StockMateCommandsTableV3"u8,
                3,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("指令"u8, ImGuiTableColumnFlags.WidthFixed, 190f);
            ImGui.TableSetupColumn("说明"u8, ImGuiTableColumnFlags.WidthFixed, 420f);
            ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, 80f);
            ImGui.TableHeadersRow();

            this.DrawCommandRow("/stockmate", "打开或关闭 StockMate 主窗口");
            this.DrawCommandRow("/stockmate status", "在聊天栏输出当前规则策略摘要");
            this.DrawCommandRow("/stockmate reset", "将规则策略恢复为默认配置并保存");

            ImGui.EndTable();
        }
    }

    private void DrawCommandRow(string command, string description)
    {
        ImGui.TableNextRow();
        ImGui.PushID(command);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorAccent, command);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(description);

        ImGui.TableNextColumn();
        if (ImGui.SmallButton("复制"u8))
        {
            ImGui.SetClipboardText(command);
            this.lastCopiedCommand = command;
            this.lastCopiedAtTick = Environment.TickCount64;
        }

        ImGui.PopID();
    }
}
