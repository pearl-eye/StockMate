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
        this.DrawCommands();
    }

    private void DrawCommands()
    {
        UiFormat.DrawSectionHeader("聊天指令", "点击“复制”，在游戏聊天栏粘贴指令并发送。");

        if (!string.IsNullOrEmpty(this.lastCopiedCommand))
        {
            if (Environment.TickCount64 - this.lastCopiedAtTick < 3000)
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"已复制指令：{this.lastCopiedCommand}");
                ImGui.Spacing();
            }
            else
            {
                this.lastCopiedCommand = null;
            }
        }

        var tableHeight = MathF.Max(UiTheme.Scaled(140f), ImGui.GetContentRegionAvail().Y);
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
            ImGui.TableSetupColumn("指令"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(190f));
            ImGui.TableSetupColumn("说明"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(420f));
            ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(80f));
            ImGui.TableHeadersRow();

            this.DrawCommandRow("/stockmate", "打开或关闭主窗口");
            this.DrawCommandRow("/stockmate status", "查看界面模式、市价查询状态和材料评估规则");
            this.DrawCommandRow("/stockmate ui native", "传唤铃快捷栏和备料面板使用游戏原生界面");
            this.DrawCommandRow("/stockmate ui imgui", "传唤铃快捷栏和备料面板使用经典界面");
            this.DrawCommandRow("/stockmate ui style standard", "更换原生窗框样式（可选 standard、island、occult、bluemage、cosmic、lobby）");
            this.DrawCommandRow("/stockmate reset", "恢复默认材料评估规则");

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
