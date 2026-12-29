using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using StockMate.Market;

namespace StockMate.Windows;

internal sealed class MarketWorldPricesModal
{
    private static readonly string[] Centers = ["全部", "陆行鸟", "莫古力", "猫小胖", "豆豆柴"];
    private readonly Plugin plugin;
    private CancellationTokenSource? cancellation;
    private Task<MarketItemWorldListingSummary?>? query;
    private InventoryRowViewModel? item;
    private bool requestOpen;
    private bool isOpen;
    private int center;

    public MarketWorldPricesModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Open(InventoryRowViewModel row)
    {
        this.item = row;
        this.center = 0;
        this.requestOpen = true;
        this.isOpen = true;
        this.Refresh();
    }

    public void Close()
    {
        this.Cancel();
        this.item = null;
        this.isOpen = false;
        this.requestOpen = false;
    }

    public void Draw()
    {
        if (this.item is not { } row)
        {
            return;
        }

        var title = $"{row.DisplayName} · 各服务器市价###StockMateMarketWorldPrices";
        if (this.requestOpen)
        {
            ImGui.OpenPopup(title);
            this.requestOpen = false;
        }

        if (!ImGui.BeginPopupModal(title, ref this.isOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            this.Close();
            return;
        }

        UiFormat.DrawGameIcon(this.plugin.TextureProvider, row.IconId, row.IsHq, 24f);
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorGold, row.DisplayName);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(120f));
        if (ImGui.BeginCombo("大区", Centers[this.center]))
        {
            for (var i = 0; i < Centers.Length; i++)
            {
                if (ImGui.Selectable(Centers[i], i == this.center))
                {
                    this.center = i;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(this.query?.IsCompleted == false);
        if (ImGui.Button("重新查询"))
        {
            this.Refresh();
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("关闭") || !this.plugin.Configuration.Market.Enabled)
        {
            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        if (this.query is { IsCompleted: false })
        {
            ImGui.TextUnformatted("正在查询各服务器市价…");
        }
        else if (this.query is { IsCompletedSuccessfully: true, Result: { } summary })
        {
            this.DrawOffers(summary);
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "暂时无法取得市价，请稍后重新查询。");
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        ImGui.EndPopup();
        if (!this.isOpen)
        {
            this.Close();
        }
    }

    private void DrawOffers(MarketItemWorldListingSummary summary)
    {
        if (summary.IsTruncated)
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, "仅统计前 100 条在售记录，价格和数量可能不完整。");
        }

        var any = false;
        if (ImGui.BeginTable("##worldOffers", 7, ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable,
            new Vector2(UiTheme.Scaled(760f), UiTheme.Scaled(340f))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("服务器");
            ImGui.TableSetupColumn("大区");
            ImGui.TableSetupColumn("NQ 最低价");
            ImGui.TableSetupColumn("NQ 件数");
            ImGui.TableSetupColumn("HQ 最低价");
            ImGui.TableSetupColumn("HQ 件数");
            ImGui.TableSetupColumn("更新时间");
            ImGui.TableHeadersRow();
            foreach (var offer in summary.Offers)
            {
                if (this.center != 0 && offer.DataCenterName != Centers[this.center])
                {
                    continue;
                }

                any = true;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(offer.WorldName);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(offer.DataCenterName);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(offer.MinNqPrice?.ToString("N0") ?? "—");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{offer.NqListingCount:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(offer.MinHqPrice?.ToString("N0") ?? "—");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{offer.HqListingCount:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(UiFormat.FormatRelativeTime(offer.LastUploadUtc));
            }

            ImGui.EndTable();
        }

        if (!any)
        {
            ImGui.TextUnformatted("本次查询未找到所选范围的在售记录。");
        }
    }

    private void Refresh()
    {
        this.Cancel();
        this.cancellation = new CancellationTokenSource();
        this.query = this.plugin.Market.FetchItemWorldOffersAsync(
            this.item!.ItemId, this.plugin.Inventory.GetWorldName, this.cancellation.Token);
    }

    private void Cancel()
    {
        this.cancellation?.Cancel();
        this.cancellation?.Dispose();
        this.cancellation = null;
        this.query = null;
    }
}
