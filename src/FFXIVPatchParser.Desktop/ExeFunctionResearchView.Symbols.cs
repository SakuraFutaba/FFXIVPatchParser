using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private static readonly Regex CppSymbols = new("""//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<literal>\b0x[0-9a-fA-F]+\b)|(?<name>[A-Za-z_][A-Za-z0-9_]*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VerifiedCppName = new(@"^[A-Za-z_]\w*(?:[.:]+[A-Za-z_]\w*)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private Dictionary<uint, string> localNames = [];
    private Dictionary<string, uint> localAddresses = new(StringComparer.Ordinal);
    private Dictionary<string, uint> originalCppNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> generatedCppNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguousCppNames = new(StringComparer.Ordinal);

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
        if (localAddresses.TryGetValue(name, out rva) || originalCppNames.TryGetValue(name, out rva) ||
            generatedCppNames.TryGetValue(name, out rva)) return true;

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

    private string[] CppDisplayLines(IReadOnlyList<ClientDecompiledLine> lines, bool generated)
    {
        if (index is not { } current || !generated && localNames.Count == 0)
            return lines.Select(line => line.Text).ToArray();
        if (generated)
        {
            generatedCppNames.Clear();
            ambiguousCppNames.Clear();
        }
        var locals = generated ? analysis?.Entry.CppLocalNames : null;
        string original = string.Join('\n', lines.Select(line => line.Text));
        return CppSymbols.Replace(original, match =>
        {
            var name = match.Groups["name"];
            uint address;
            if (name.Success)
            {
                if (!TryCppSymbol(name.Value, out address))
                    return locals?.GetValueOrDefault(name.Value) ?? match.Value;
            }
            else if (generated && match.Groups["literal"] is { Success: true } literal &&
                     ulong.TryParse(literal.Value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong va) &&
                     current.ContainsImageAddress(va))
            {
                address = (uint)(va - current.ImageBase);
            }
            else return match.Value;

            if (LocalSymbolName(address) is { } alias) return alias;
            if (!generated) return match.Value;
            var verified = locals?.GetValueOrDefault(match.Value) ?? current.FindVerifiedSymbolName(address);
            if (verified == null || !VerifiedCppName.IsMatch(verified)) return match.Value;
            string[] pieces = verified.Split(['.', ':'], StringSplitOptions.RemoveEmptyEntries);
            string leaf = pieces[^1];
            if (!ambiguousCppNames.Contains(leaf) &&
                !generatedCppNames.TryAdd(leaf, address) && generatedCppNames[leaf] != address)
            {
                generatedCppNames.Remove(leaf);
                ambiguousCppNames.Add(leaf);
            }
            return string.Join("::", pieces.TakeLast(2));
        }).Split('\n');
    }

    private uint? AddressForCodeOperation(CppCodeEditor? editor = null, bool useDirectory = false, bool rename = false)
    {
        if (useDirectory) return (FunctionList.SelectedItem as FunctionChoice)?.Rva ?? analysis?.Entry.Rva;
        if (editor != null)
        {
            var document = cppDocument;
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
            if (!name.Success || column < name.Index || column > name.Index + name.Length) continue;
            if (TryCppSymbol(name.Value, out uint rva)) return rva;
            if (IsFollowingCall(text, name) && FindUniqueCuratedFunction(name.Value) is { } function) return function.Rva;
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
        if (!EditFunctionComment(FunctionCommentAnchor.Symbol(rva), $"RVA {Hex(rva)} · {priorName}", rename: true, symbolName: priorName)) return;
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
        RefreshCppSymbols(CppEditor, cppDocument);
        if (currentPage == "calls") PopulateCallRows(active);
    }

    private static readonly IComparer<FunctionChoice> FunctionAddressComparer =
        Comparer<FunctionChoice>.Create((a, b) => a.Rva.CompareTo(b.Rva));
}
