using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private static readonly Regex CppSymbols = new("""//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<name>[A-Za-z_][A-Za-z0-9_]*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private Dictionary<uint, string> localNames = [];
    private Dictionary<string, uint> localAddresses = new(StringComparer.Ordinal);
    private Dictionary<string, uint> originalCppNames = new(StringComparer.Ordinal);

    private string? LocalSymbolName(uint rva) => localNames.GetValueOrDefault(rva);

    private FunctionChoice DescribeChoice(ClientFunctionDirectoryEntry entry, ClientFunctionEntry? known) =>
        new(entry, known, LocalSymbolName(entry.Rva));

    private void LoadLocalSymbolNames()
    {
        localNames = GetFunctionComments()?.GetSymbols() ?? [];
        localAddresses = localNames.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
        UpdateCppSymbolIndex();
    }

    private void UpdateCppSymbolIndex()
    {
        originalCppNames = new(StringComparer.Ordinal);
        if (index is not { } current) return;
        foreach (uint rva in localNames.Keys)
        {
            if (current.FindFunction(rva) is { } function && rva == function.Rva)
                originalCppNames.TryAdd(function.Name, rva);
            foreach (string name in current.FindSymbolNames(rva))
                if (Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant))
                    originalCppNames.TryAdd(name, rva);
        }
    }

    private bool TryCppSymbol(string name, out uint rva)
    {
        if (localAddresses.TryGetValue(name, out rva) || originalCppNames.TryGetValue(name, out rva)) return true;

        rva = 0;
        if (index is not { } current) return false;
        int underscore = name.IndexOf('_');
        if (underscore < 0 ||
            !ulong.TryParse(name.AsSpan(underscore + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value))
            return false;
        string prefix = name[..underscore];
        if (prefix is "FUN" or "DAT" or "LAB" or "PTR" or "UNK" or "EXT")
        {
            if (value < current.ImageBase || value - current.ImageBase > uint.MaxValue) return false;
            value -= current.ImageBase;
        }
        else if (prefix is not ("sub" or "loc" or "off" or "byte" or "word" or "dword" or "qword")) return false;
        if (value > uint.MaxValue || !current.ContainsImageAddress(current.ImageBase + value)) return false;
        rva = (uint)value;
        return true;
    }

    private string[] CppDisplayLines(IReadOnlyList<ClientDecompiledLine> lines)
    {
        if (localNames.Count == 0) return lines.Select(line => line.Text).ToArray();
        string original = string.Join('\n', lines.Select(line => line.Text));
        return CppSymbols.Replace(original, match =>
        {
            var name = match.Groups["name"];
            return name.Success && TryCppSymbol(name.Value, out uint address) && LocalSymbolName(address) is { } alias
                ? alias : match.Value;
        }).Split('\n');
    }

    private uint? AddressForCodeOperation(CppCodeEditor? editor = null, bool useDirectory = false, bool rename = false)
    {
        if (useDirectory) return (FunctionList.SelectedItem as FunctionChoice)?.Rva ?? analysis?.Entry.Rva;
        if (editor != null)
        {
            var document = editor == ReviewedCppEditor ? reviewedCpp : generatedCpp;
            int line = editor.CaretLine;
            if (document != null && (uint)line < (uint)document.Lines.Count)
            {
                uint? symbol = CppAddressAtCaret(editor, line);
                if (symbol.HasValue) return symbol;
                if (!rename && document.Lines[line].Rvas is { Count: > 0 } anchors)
                    return AddressAtInstruction(anchors[0]) ?? anchors[0];
            }
            return analysis?.Entry.Rva;
        }
        if (AssemblyRows.SelectedItem is AssemblyRow row)
            return AddressAtInstruction(row.Instruction.Rva) ?? (rename ? analysis?.Entry.Rva : row.Instruction.Rva);
        return analysis?.Entry.Rva;
    }

    private uint? CppAddressAtCaret(CppCodeEditor editor, int line)
    {
        var documentLine = editor.Document.GetLineByNumber(line + 1);
        string text = editor.Document.GetText(documentLine);
        int column = editor.CaretOffset - documentLine.Offset;
        foreach (Match match in CppSymbols.Matches(text))
        {
            var name = match.Groups["name"];
            if (name.Success && column >= name.Index && column <= name.Index + name.Length && TryCppSymbol(name.Value, out uint rva))
                return rva;
        }
        return null;
    }

    private uint? AddressAtInstruction(uint rva)
    {
        if (index is not { } current || analysis is not { } function) return null;
        int low = 0, high = function.Instructions.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (function.Instructions[mid].Rva < rva) low = mid + 1;
            else high = mid;
        }
        if (low == function.Instructions.Count || function.Instructions[low].Rva != rva) return null;
        var row = function.Instructions[low];
        if (row.TargetRva is { } target && current.ContainsImageAddress(current.ImageBase + target)) return target;
        uint? operand = current.FormatInstruction(row).FirstOrDefault(token => token.AddressRva.HasValue).AddressRva;
        return operand is { } address && current.ContainsImageAddress(current.ImageBase + address) ? address : null;
    }

    private void RenameSelectedSymbol(object sender, RoutedEventArgs e) => RenameAddress(AddressForCodeOperation(rename: true));

    private void RenameAddress(uint? address)
    {
        if (address is not { } rva || index == null) return;
        string priorName = LocalSymbolName(rva) ?? index.FindSymbolNames(rva).FirstOrDefault() ??
            (index.FindFunction(rva) is { } entry && entry.Rva == rva ? entry.Name : Hex(rva));
        if (!EditFunctionComment(FunctionCommentAnchor.Symbol(rva), $"RVA {Hex(rva)} · {priorName}", rename: true)) return;
        LoadLocalSymbolNames();
        var known = FindDirectoryEntry(rva);
        if (known != null && known.Rva == rva)
        {
            var updated = DescribeChoice(known.Directory, known.Entry);
            var entries = (FunctionChoice[])functions.Clone();
            int position = Array.BinarySearch(entries, known, FunctionAddressComparer);
            if (position >= 0) entries[position] = updated;
            functions = entries;
            if (ReferenceEquals(selection, known)) selection = updated;
        }
        if (manualChoice is { } manual && manual.Rva == rva)
        {
            manualChoice = DescribeChoice(manual.Directory, manual.Entry);
            if (ReferenceEquals(selection, manual)) selection = manualChoice;
        }
        UpdateFunctionList();
        if (analysis is not { } active) return;
        ShowHeading(active.Entry);
        if (AssemblyRows.ItemsSource is AssemblyRow[] rows)
            foreach (var row in rows) row.RefreshSymbols();
        RefreshCppSymbols(CppEditor, generatedCpp);
        RefreshCppSymbols(ReviewedCppEditor, reviewedCpp);
        if (currentPage == "calls") PopulateCallRows(active);
    }

    private static readonly IComparer<FunctionChoice> FunctionAddressComparer =
        Comparer<FunctionChoice>.Create((a, b) => a.Rva.CompareTo(b.Rva));
}
