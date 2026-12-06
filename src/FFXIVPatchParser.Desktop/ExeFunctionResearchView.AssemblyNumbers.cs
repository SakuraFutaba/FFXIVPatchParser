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

    private static ClientInstructionToken[]? FormatAssemblyNumbers(ClientInstructionToken[]? tokens,
        IReadOnlyDictionary<int, CodeNumberRadix>? radices)
    {
        if (tokens == null || radices == null) return tokens;
        int slot = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!IsAssemblyNumberSlot(tokens[i].Kind)) continue;
            if (!radices.TryGetValue(slot++, out var radix) || !TryAssemblyMagnitude(tokens[i], out ulong magnitude)) continue;
            string sign = tokens[i].Text.StartsWith('-') ? "-" : "";
            tokens[i] = tokens[i] with { Text = sign + CodeNumberRadixMenu.Format(magnitude, radix) };
        }
        return tokens;
    }

    private static bool IsAssemblyNumberSlot(ClientInstructionTokenKind kind) => kind is ClientInstructionTokenKind.Number or
        ClientInstructionTokenKind.Address or ClientInstructionTokenKind.FunctionSymbol or ClientInstructionTokenKind.VirtualTableSymbol or
        ClientInstructionTokenKind.InstanceSymbol or ClientInstructionTokenKind.StaticSymbol;

    private static bool TryAssemblyMagnitude(ClientInstructionToken token, out ulong magnitude)
    {
        magnitude = 0;
        return token.Kind is ClientInstructionTokenKind.Number or ClientInstructionTokenKind.Address &&
            CodeNumberRadixMenu.TryParse(token.Text.AsSpan(token.Text.StartsWith('-') ? 1 : 0), out magnitude);
    }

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
            if (!IsAssemblyNumberSlot(token.Kind)) continue;
            if (inline is Run run && (ReferenceEquals(run, hit) || AssemblyHoverBounds(text, run).Contains(point)) &&
                TryAssemblyMagnitude(token, out ulong magnitude))
            {
                string sign = token.Text.StartsWith('-') || position > 1 && tokens[position - 2].Text == "-" ? "-" : "";
                int selectedSlot = slot;
                assemblyRadixItems = CodeNumberRadixMenu.CreateItems(radix => sign + CodeNumberRadixMenu.Format(magnitude, radix),
                    radix => SetAssemblyRadix(row, selectedSlot, radix));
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
