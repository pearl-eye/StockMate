using System;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Windows;

namespace StockMate.Ui;

internal sealed class ImGuiUiHost : IImGuiUiSurface
{
    private readonly WindowSystem windowSystem = new("StockMate");
    private readonly MainWindow mainWindow;
    private readonly BellQuickBarWindow bellQuickBar;
    private readonly RecipeNoteOverlay recipeNoteOverlay;
    private bool disposed;

    public ImGuiUiHost(
        Plugin plugin,
        IGameGui gameGui,
        RecipeNoteRestockController recipeNoteController,
        Func<InventoryScope, InventoryPageModel> getInventoryModel,
        Action openMainWindow,
        Action openOrgBagReturn)
    {
        this.mainWindow = new MainWindow(plugin, getInventoryModel);
        this.bellQuickBar = new BellQuickBarWindow(plugin, gameGui, openOrgBagReturn, openMainWindow);
        this.recipeNoteOverlay = new RecipeNoteOverlay(plugin, gameGui, recipeNoteController, openMainWindow);
        this.windowSystem.AddWindow(this.mainWindow);
    }

    public void ToggleMainWindow() => this.mainWindow.Toggle();

    public void OpenMainWindow(NavPage? page = null)
    {
        if (page.HasValue)
        {
            this.mainWindow.OpenPage(page.Value);
            return;
        }

        this.mainWindow.IsOpen = true;
        this.mainWindow.BringToFront();
    }

    public void OpenItemUsageModal(uint itemId) => this.mainWindow.OpenItemUsageModal(itemId);

    public void LocateItemInPlayerBag(uint itemId) => this.mainWindow.LocateItemInPlayerBag(itemId);

    public void OpenOrganizationBagReturn() => this.mainWindow.OpenOrganizationBagReturn();

    public void Draw(bool suppressBellQuickBar, bool suppressRecipeNoteOverlay)
    {
        if (this.disposed)
        {
            return;
        }

        this.windowSystem.Draw();
        if (!suppressBellQuickBar)
        {
            this.bellQuickBar.Draw();
        }

        if (!suppressRecipeNoteOverlay)
        {
            this.recipeNoteOverlay.Draw();
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.mainWindow.Dispose();
        this.windowSystem.RemoveAllWindows();
    }
}
