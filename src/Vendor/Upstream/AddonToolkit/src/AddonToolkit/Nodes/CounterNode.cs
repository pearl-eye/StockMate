using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>
///     游戏原生计数器节点实现。
/// </summary>
public unsafe class CounterNode : PartsNodeBase<AtkCounterNode>
{
    public CounterNode() : base(NodeType.Counter)
    {
        Node->PartsList = PartsList.InternalPartsList;

        NumberWidth   = 10;
        CommaWidth    = 8;
        SpaceWidth    = 6;
        TextAlignment = AlignmentType.Right;
        CounterWidth  = 32;
        Font          = CounterFont.MoneyFont;
    }

    public uint NumberWidth
    {
        get => Node->NumberWidth;
        set => Node->NumberWidth = (byte)value;
    }

    public uint CommaWidth
    {
        get => Node->CommaWidth;
        set => Node->CommaWidth = (byte)value;
    }

    public uint SpaceWidth
    {
        get => Node->SpaceWidth;
        set => Node->SpaceWidth = (byte)value;
    }

    public AlignmentType TextAlignment
    {
        get => (AlignmentType)Node->TextAlign;
        set => Node->TextAlign = (ushort)value;
    }

    public float CounterWidth
    {
        get => Node->CounterWidth;
        set => Node->CounterWidth = value;
    }

    public int Number
    {
        get => int.Parse(Node->NodeText.ToString());
        set => SetNumber(value);
    }

    public ReadOnlySeString String
    {
        get => Node->NodeText.AsSpan();
        set => Node->SetText(ParseString(value));
    }

    public CounterFont Font
    {
        get;
        set
        {
            field = value;

            var (fontPath, partSize) = value switch
            {
                CounterFont.MoneyFont   => ("ui/uld/Money_Number.tex", new Vector2(22.0f,   22.0f)),
                CounterFont.ChocoboRace => ("ui/uld/RaceChocoboNum.tex", new Vector2(30.0f, 60.0f)),
                CounterFont.Emj         => ("ui/uld/Emj_Number.tex", new Vector2(15.0f,     30.0f)),
                _                       => (string.Empty, Vector2.Zero)
            };

            if (fontPath != string.Empty &&
                partSize != Vector2.Zero)
            {
                TextureSize = partSize;
                LoadTexture(fontPath);
            }
        }
    }

    protected override void ClearNativePartsList() =>
        Node->PartsList = null;

    private static ReadOnlySeString ParseString
    (
        ReadOnlySeString value
    ) =>
        SeStringBuilder.Build(value, static (builder, text) => builder.Append(text));

    private void SetNumber
    (
        int value
    )
    {
        using var _               = SeStringBuilder.Rent(out var builder);
        var       evaluatedString = ISeStringEvaluator.Instance().EvaluateFromAddon(18, [value]);

        foreach (var payload in evaluatedString)
        {
            switch (payload.Type)
            {
                case ReadOnlySePayloadType.Macro when payload.MacroCode is MacroCode.NonBreakingSpace:
                    builder.Append(' ');
                    break;

                default:
                    builder.Append(payload);
                    break;
            }
        }

        Node->SetText(builder.GetViewAsSpan());
    }
}
