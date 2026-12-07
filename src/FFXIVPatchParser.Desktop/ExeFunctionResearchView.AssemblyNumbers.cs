using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private readonly Dictionary<uint, Dictionary<int, CodeNumberRadix>> assemblyRadices = [];
    private MenuItem[] assemblyRadixItems = [];
    private readonly Separator assemblyRadixSeparator = new();
    private AssemblyRow? assemblyContextRow;

    internal static ClientInstructionToken[]? FormatAssemblyNumbers(ClientInstructionToken[]? tokens,
        IReadOnlyDictionary<int, CodeNumberRadix>? radices)
    {
        if (tokens == null || radices == null) return tokens;
        int slot = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!IsAssemblyNumberSlot(tokens[i])) continue;
            if (!radices.TryGetValue(slot++, out var radix) || !TryAssemblyValue(tokens[i], out ulong bits)) continue;
            var token = tokens[i];
            string value = AssemblyValueText(token, bits, radix);
            if (token.NumberByteCount > 0 && i > 0 && tokens[i - 1] is
                { Kind: ClientInstructionTokenKind.Punctuation, Text: "+" or "-" } op)
            {
                // Iced 将正负号拆成独立 token。位移保留运算符，立即数自带符号。
                bool binary = i >= 2 && tokens[i - 2].Kind is ClientInstructionTokenKind.Register or ClientInstructionTokenKind.Number;
                if (binary && radix is CodeNumberRadix.Float or CodeNumberRadix.Double)
                {
                    string floatingType = radix == CodeNumberRadix.Float ? "float" : "double";
                    value = $"std::bit_cast<int{token.NumberByteCount * 8}_t>({floatingType}({value}))";
                }
                else if (binary && op.Text == "-" && !value.StartsWith('-'))
                {
                    value = $"int{token.NumberByteCount * 8}_t({value})";
                }
                bool negative = value.StartsWith('-');
                tokens[i - 1] = op with { Text = !binary ? "" : negative ? "-" : "+" };
                if (binary && negative) value = value[1..];
            }
            tokens[i] = token with { Text = value };
        }
        return tokens;
    }

    internal static bool IsAssemblyNumberSlot(ClientInstructionToken token) => !token.RawNumberBytes.IsEmpty || token.Kind is ClientInstructionTokenKind.Number or
        ClientInstructionTokenKind.Address or ClientInstructionTokenKind.FunctionSymbol or ClientInstructionTokenKind.VirtualTableSymbol or
        ClientInstructionTokenKind.InstanceSymbol or ClientInstructionTokenKind.StaticSymbol;

    internal static bool CanUseAssemblyNumberAsId(ClientInstructionToken token) =>
        token.RawNumberBytes.IsEmpty && !token.IsNegativeLiteral && !token.IsFloatingLiteral;

    internal static bool TryAssemblyValue(ClientInstructionToken token, out ulong bits)
    {
        bits = 0;
        if (!token.RawNumberBytes.IsEmpty) return true;
        if (token.Kind is not (ClientInstructionTokenKind.Number or ClientInstructionTokenKind.Address)) return false;
        if (token.RawNumber is ulong raw)
        {
            bits = raw;
            return true;
        }
        return CodeNumberRadixMenu.TryParse(token.Text.AsSpan(token.Text.StartsWith('-') ? 1 : 0), out bits);
    }

    internal static string AssemblyValueText(ClientInstructionToken token, ulong bits, CodeNumberRadix radix) =>
        !token.RawNumberBytes.IsEmpty ? CodeNumberRadixMenu.FormatBits(token.RawNumberBytes.Span, radix) :
        token.RawNumber.HasValue ? CodeNumberRadixMenu.FormatBits(bits, token.NumberByteCount, radix) :
        (token.Text.StartsWith('-') ? "-" : "") + CodeNumberRadixMenu.Format(bits, radix);

    private void PopulateAssemblyNumberMenu(AssemblyRow? row, DependencyObject? hit)
    {
        var menu = AssemblyRows.ContextMenu;
        foreach (var item in assemblyRadixItems) menu.Items.Remove(item);
        menu.Items.Remove(assemblyRadixSeparator);
        assemblyRadixItems = [];

        var text = hit is Run { Parent: AssemblySyntaxText owner } ? owner : hit as AssemblySyntaxText;
        if (row == null || text?.Segments is not { } tokens) return;
        DependencyObject? parent = text;
        while (parent != null && parent is not DataGridCell) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not DataGridCell cell || cell.Column != AssemblyInstructionColumn) return;

        var point = Mouse.GetPosition(text);
        int slot = 0;
        int position = 0;
        foreach (Inline inline in text.Inlines)
        {
            if (position >= tokens.Count) break;
            var token = tokens[position++];
            if (!IsAssemblyNumberSlot(token)) continue;
            if (inline is Run run && (ReferenceEquals(run, hit) || AssemblyHoverBounds(text, run).Contains(point)) &&
                TryAssemblyValue(token, out ulong bits))
            {
                int selectedSlot = slot;
                assemblyRadixItems = CodeNumberRadixMenu.CreateItems(token.NumberByteCount, radix => AssemblyValueText(token, bits, radix),
                    radix => SetAssemblyRadix(row, selectedSlot, radix));
                if (CanUseAssemblyNumberAsId(token))
                    assemblyRadixItems = ComparisonActionCards.AddIdMenu(assemblyRadixItems, bits, text,
                        () => (referenceCardSource, source));
                for (int i = 0; i < assemblyRadixItems.Length; i++) menu.Items.Insert(i, assemblyRadixItems[i]);
                menu.Items.Insert(assemblyRadixItems.Length, assemblyRadixSeparator);
                return;
            }
            slot++;
        }
    }

    private void SetAssemblyRadix(AssemblyRow row, int slot, CodeNumberRadix radix)
    {
        if (!ReferenceEquals(index, row.Index)) return;
        if (!assemblyRadices.TryGetValue(row.Instruction.Rva, out var radices))
            assemblyRadices[row.Instruction.Rva] = radices = [];
        radices[slot] = radix;
        row.NumberRadices = radices;
        ClearAssemblyTextSelection();
        CloseInstructionTooltip();
        row.RefreshSymbols();
    }
}
