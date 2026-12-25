using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Interfaces;
using AddonToolkit.Nodes;
using AddonToolkit.Internal.Classes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Parsing.Uld;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Addons;

public class SearchAddon<T, TNode> : NativeAddon
    where TNode : ListItemNode<T>, IListItemNode, new()
{
    private ISearchMatcher<T>? matcher;
    private FlexLayoutNode?  layout;
    private bool             confirmed;

    public List<T> OptionsList
    {
        get;
        set
        {
            field = value;
            RefreshOptions();
        }
    } = [];

    public List<T> SelectedOptions { get; private set; } = [];

    public bool AllowMultiselect { get; init; }

    public Action<List<T>>? ConfirmedSelections { get; set; }

    public Func<T, IEnumerable<SearchField>>? SearchFieldsProvider { get; set; }

    public Func<IReadOnlyList<T>, Func<T, IEnumerable<SearchField>>, ISearchMatcher<T>>? MatcherFactory { get; set; }

    public Func<List<T>>? OptionsProvider { get; set; }

    public object? ItemReferenceData { get; set; }

    protected TextInputNode?      SearchInputNode { get; private set; }
    protected ListNode<T, TNode>? ResultsListNode { get; private set; }

    public void RefreshOptions()
    {
        matcher?.Dispose();
        matcher = null;

        if (ResultsListNode is null)
            return;

        matcher = MatcherFactory is not null ?
                      MatcherFactory(OptionsList, GetSearchFields) :
                      new DefaultSearchMatcher<T>(OptionsList, GetSearchFields);
        ResultsListNode.ClearSelection();
        OnSearchInputReceived(SearchInputNode?.String ?? default);
    }

    protected virtual IEnumerable<SearchField> GetSearchFields(T option) =>
        SearchFieldsProvider is not null ?
            SearchFieldsProvider(option) :
            [new SearchField(option?.ToString() ?? string.Empty, NAME_WEIGHT, NAME_PINYIN_WEIGHT)];

    protected virtual void OnSearchInputReceived(ReadOnlySeString searchString)
    {
        if (ResultsListNode is null)
            return;

        var query = searchString.ToString();
        ResultsListNode.OptionsList = string.IsNullOrWhiteSpace(query) ?
                                          OptionsList :
                                          [.. matcher?.Search(query) ?? []];
    }

    protected virtual void OnSearchInputComplete(ReadOnlySeString searchString) { }

    protected virtual void OnConfirmClicked()
    {
        if (confirmed)
            return;

        confirmed       = true;
        SelectedOptions = [.. ResultsListNode?.SelectedItems ?? []];
        var selections = new List<T>(SelectedOptions);
        Close();
        ConfirmedSelections?.Invoke(selections);
    }

    protected virtual void OnCancelClicked()
    {
        SelectedOptions = [];
        Close();
    }

    protected override unsafe void OnSetup(AtkUnitBase* addon, Span<AtkValue> atkValueSpan)
    {
        base.OnSetup(addon, atkValueSpan);
        confirmed       = false;
        SelectedOptions = [];

        if (OptionsProvider is not null)
            OptionsList = OptionsProvider();

        SearchInputNode = new TextInputNode
        {
            Height          = CONTROL_HEIGHT,
            OnInputReceived = OnSearchInputReceived,
            OnInputComplete = OnSearchInputComplete,
            OnEscapeEntered = OnCancelClicked,
            IsInitialFocus  = true
        };
        SearchInputNode.ApplySearchPlaceholder();

        ResultsListNode = new ListNode<T, TNode>
        {
            NodeReferenceData      = ItemReferenceData,
            OptionsList            = [],
            AllowMultipleSelection = AllowMultiselect,
            ItemSpacing            = RESULT_SPACING
        };

        var buttonRow = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Horizontal,
            Height      = CONTROL_HEIGHT,
            ItemSpacing = CONTENT_SPACING,
            InitialNodes =
            [
                new ButtonNode
                {
                    Size      = new Vector2(BUTTON_WIDTH, CONTROL_HEIGHT),
                    TextID    = CONFIRM_TEXT_ID,
                    SheetType = NodeData.SheetType.Addon,
                    OnClick   = OnConfirmClicked
                },
                new ButtonNode
                {
                    Size      = new Vector2(BUTTON_WIDTH, CONTROL_HEIGHT),
                    TextID    = CANCEL_TEXT_ID,
                    SheetType = NodeData.SheetType.Addon,
                    OnClick   = OnCancelClicked
                }
            ]
        };

        layout = new FlexLayoutNode
        {
            Orientation = LayoutOrientation.Vertical,
            CrossAlign  = LayoutAlignment.Stretch,
            ItemSpacing = CONTENT_SPACING
        };
        layout.AddNode(SearchInputNode);
        layout.AddNode(ResultsListNode, LayoutItemOptions.FillHeight);
        layout.AddNode(buttonRow);
        layout.AttachNode(this);
        WindowNode?.OnSizeUpdated += UpdateLayout;
        UpdateLayout();
        RefreshOptions();
    }

    protected override unsafe void OnHide(AtkUnitBase* addon)
    {
        if (!confirmed)
            SelectedOptions = [];

        base.OnHide(addon);
    }

    protected override unsafe void OnFinalize(AtkUnitBase* addon)
    {
        WindowNode?.OnSizeUpdated -= UpdateLayout;
        matcher?.Dispose();
        matcher         = null;
        layout          = null;
        SearchInputNode = null;
        ResultsListNode = null;
        base.OnFinalize(addon);
    }

    private void UpdateLayout()
    {
        if (layout is null)
            return;

        layout.Position = ContentStartPosition;
        layout.Size     = ContentSize;
    }

    #region 常量

    public const int NAME_WEIGHT          = 1000;
    public const int NAME_PINYIN_WEIGHT   = 800;
    public const int DETAIL_WEIGHT        = 600;
    public const int DETAIL_PINYIN_WEIGHT = 400;

    private const float CONTROL_HEIGHT  = 28.0f;
    private const float BUTTON_WIDTH    = 100.0f;
    private const float CONTENT_SPACING = 8.0f;
    private const float RESULT_SPACING  = 2.0f;
    private const uint  CONFIRM_TEXT_ID = 1;
    private const uint  CANCEL_TEXT_ID  = 2;

    #endregion
}
