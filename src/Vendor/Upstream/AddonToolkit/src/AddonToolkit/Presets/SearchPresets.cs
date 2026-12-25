using AddonToolkit.Addons;
using AddonToolkit.Nodes;
using Dalamud.Game.Text;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace AddonToolkit.Presets;

public static class SearchPresets
{
    public static SearchAddon<string, TextListItemNode<string>> CreateString(string internalName, string title) =>
        new()
        {
            InternalName = internalName,
            Title        = title,
            SearchFieldsProvider = static option =>
            [
                new SearchField
                    (option, SearchAddon<string, TextListItemNode<string>>.NAME_WEIGHT, SearchAddon<string, TextListItemNode<string>>.NAME_PINYIN_WEIGHT)
            ]
        };

    public static SearchAddon<ClassJob, IconListItemNode<ClassJob>> CreateClassJob(string internalName, string title) =>
        new()
        {
            InternalName = internalName,
            Title        = title,
            ItemReferenceData = new Action<IconListItemNode<ClassJob>, ClassJob>
            (static (node, item) =>
                {
                    node.IconNode.IconID         = item.RowId + CLASS_JOB_ICON_OFFSET;
                    node.LabelTextNode.String    = item.Name;
                    node.SubLabelTextNode.String = item.Abbreviation;
                    node.IDTextNode.String       = item.RowId.ToString();
                }
            ),
            SearchFieldsProvider = static option =>
            [
                new SearchField
                (
                    option.Name.ToString(),
                    SearchAddon<ClassJob, IconListItemNode<ClassJob>>.NAME_WEIGHT,
                    SearchAddon<ClassJob, IconListItemNode<ClassJob>>.NAME_PINYIN_WEIGHT
                ),
                new SearchField(option.Abbreviation.ToString(), SearchAddon<ClassJob, IconListItemNode<ClassJob>>.DETAIL_WEIGHT, 0)
            ]
        };

    public static void BindItemNode
    (
        IconListItemNode<Item> node,
        Item                   item
    )
    {
        node.IconNode.IconID         = item.Icon;
        node.LabelTextNode.String    = item.Name.ToString();
        node.SubLabelTextNode.String = item.ItemSearchCategory.ValueNullable?.Name.ToString() ?? string.Empty;
        node.IDTextNode.String       = item.RowId.ToString();
        node.ItemTooltip             = item.RowId;
    }

    public static SearchAddon<Item, IconListItemNode<Item>> CreateItem(string internalName, string title) =>
        new()
        {
            InternalName      = internalName,
            Title             = title,
            ItemReferenceData = new Action<IconListItemNode<Item>, Item>(BindItemNode),
            SearchFieldsProvider = static option =>
            [
                new SearchField
                    (option.Name.ToString(), SearchAddon<Item, IconListItemNode<Item>>.NAME_WEIGHT, SearchAddon<Item, IconListItemNode<Item>>.NAME_PINYIN_WEIGHT),
                new SearchField
                (
                    option.ItemUICategory.ValueNullable?.Name.ToString() ?? string.Empty,
                    SearchAddon<Item, IconListItemNode<Item>>.DETAIL_WEIGHT,
                    SearchAddon<Item, IconListItemNode<Item>>.DETAIL_PINYIN_WEIGHT
                )
            ]
        };

    public static unsafe SearchAddon<RaptureGearsetModule.GearsetEntry, IconListItemNode<RaptureGearsetModule.GearsetEntry>> CreateGearset
        (string internalName, string title) =>
        new()
        {
            InternalName = internalName,
            Title        = title,
            OptionsProvider = static () =>
            {
                var module  = RaptureGearsetModule.Instance();
                var options = new List<RaptureGearsetModule.GearsetEntry>();

                foreach (var entry in module->Entries)
                {
                    if ((entry.Flags & RaptureGearsetModule.GearsetFlag.Exists) != 0)
                        options.Add(entry);
                }

                options.Sort(static (left, right) => left.Id.CompareTo(right.Id));
                return options;
            },
            ItemReferenceData = new Action<IconListItemNode<RaptureGearsetModule.GearsetEntry>, RaptureGearsetModule.GearsetEntry>
            (static (node, item) =>
                {
                    node.IconNode.IconID         = item.ClassJob + CLASS_JOB_ICON_OFFSET;
                    node.LabelTextNode.String    = item.NameString;
                    node.SubLabelTextNode.String = $"{SeIconChar.ItemLevel.ToIconString()}{item.ItemLevel}";
                    node.IDTextNode.String       = (item.Id + 1).ToString();
                }
            ),
            SearchFieldsProvider = static option =>
            [
                new SearchField
                (
                    option.NameString,
                    SearchAddon<RaptureGearsetModule.GearsetEntry, IconListItemNode<RaptureGearsetModule.GearsetEntry>>.NAME_WEIGHT,
                    SearchAddon<RaptureGearsetModule.GearsetEntry, IconListItemNode<RaptureGearsetModule.GearsetEntry>>.NAME_PINYIN_WEIGHT
                )
            ]
        };

    public static SearchAddon<TerritoryType, BannerListItemNode<TerritoryType>> CreateTerritoryType(string internalName, string title) =>
        new()
        {
            InternalName = internalName,
            Title        = title,
            ItemReferenceData = new Action<BannerListItemNode<TerritoryType>, TerritoryType>
            (static (node, item) =>
                {
                    var fileName = item.LoadingImage.ValueNullable?.FileName.ToString();
                    node.Image.IsVisible = !string.IsNullOrEmpty(fileName);

                    if (node.Image.IsVisible)
                        node.Image.LoadTexture($"ui/loadingimage/{fileName}_hr1.tex");

                    node.Title.String       = item.PlaceName.ValueNullable?.Name.ToString()              ?? string.Empty;
                    node.Description.String = item.ContentFinderCondition.ValueNullable?.Name.ToString() ?? string.Empty;
                    node.Identifier.String  = item.RowId.ToString();
                }
            ),
            SearchFieldsProvider = static option =>
            [
                new SearchField
                (
                    option.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty,
                    SearchAddon<TerritoryType, BannerListItemNode<TerritoryType>>.NAME_WEIGHT,
                    SearchAddon<TerritoryType, BannerListItemNode<TerritoryType>>.NAME_PINYIN_WEIGHT
                ),
                new SearchField
                (
                    option.ContentFinderCondition.ValueNullable?.Name.ToString() ?? string.Empty,
                    SearchAddon<TerritoryType, BannerListItemNode<TerritoryType>>.DETAIL_WEIGHT,
                    SearchAddon<TerritoryType, BannerListItemNode<TerritoryType>>.DETAIL_PINYIN_WEIGHT
                )
            ]
        };

    #region 常量

    private const uint CLASS_JOB_ICON_OFFSET = 62000;

    #endregion
}
