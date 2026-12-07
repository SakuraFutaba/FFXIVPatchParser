using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private static readonly Regex CppSymbols = new("""//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<literal>\b0x[0-9a-fA-F]+\b)|(?<name>[A-Za-z_][A-Za-z0-9_]*)|(?<brace>\{)""",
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
        if (localAddresses.TryGetValue(name, out rva) || generatedCppNames.TryGetValue(name, out rva) ||
            originalCppNames.TryGetValue(name, out rva)) return true;

        rva = 0;
        if (index is not { } current) return false;
        int underscore = name.IndexOf('_');
        if (underscore < 0) return false;
        string prefix = name[..underscore];
        // Ghidra 的标签可以包含原名，例如 s_SolBahamutSize_14211c3f8 或 PTR_DAT_142xxxxxx。
        int valueStart = (prefix is "PTR" or "DAT" or "s" ? name.LastIndexOf('_') : underscore) + 1;
        if (prefix == "func" && name.AsSpan(valueStart).StartsWith("0x", StringComparison.OrdinalIgnoreCase)) valueStart += 2;
        if (!ulong.TryParse(name.AsSpan(valueStart), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value))
            return false;
        if (prefix is "func" or "FUN" or "DAT" or "LAB" or "PTR" or "UNK" or "EXT" or "s")
        {
            if (value < current.ImageBase || value - current.ImageBase > uint.MaxValue) return false;
            value -= current.ImageBase;
        }
        else if (prefix is not ("sub" or "loc" or "off" or "byte" or "word" or "dword" or "qword")) return false;
        if (value > uint.MaxValue || !current.ContainsImageAddress(current.ImageBase + value)) return false;
        rva = (uint)value;
        return true;
    }

    private bool TryCppSymbol(CodeToken token, out uint rva) =>
        TryCppSymbol(token.Name, out rva) || TryCppSymbol(token.Leaf, out rva) || TryCppSymbol(token.Leaf.TrimStart('_'), out rva);

    internal static string ApplyVerifiedCppLocals(string text, IReadOnlyDictionary<string, string>? locals) =>
        locals is not { Count: > 0 } ? text : CppSymbols.Replace(text, match =>
            match.Groups["name"] is { Success: true } name && locals.TryGetValue(name.Value, out var local) ? local : match.Value);

    private string[] CppDisplayLines(IReadOnlyList<ClientDecompiledLine> lines, bool generated)
    {
        if (index is not { } current)
            return lines.Select(line => line.Text).ToArray();
        if (generated)
        {
            generatedCppNames.Clear();
            ambiguousCppNames.Clear();
        }
        var locals = generated ? analysis?.Entry.CppLocalNames : null;
        var userLocals = analysis is { } shownFunction ? GetFunctionComments()?.GetCppLocalNames(shownFunction.Entry.Rva) : null;
        string original = string.Join('\n', lines.Select(line => generated ? line.AddressText ?? line.Text : line.Text));
        var displayed = CppSymbols.Replace(original, match =>
        {
            var name = match.Groups["name"];
            uint address;
            if (name.Success)
            {
                if (!TryCppSymbol(name.Value, out address) && (!generated || !TryCppSymbol(name.Value.TrimStart('_'), out address)))
                    return locals?.GetValueOrDefault(name.Value) ?? match.Value;
            }
            else if (generated && match.Groups["literal"] is { Success: true } literal &&
                     ulong.TryParse(literal.Value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong va) &&
                     current.ContainsImageAddress(va))
            {
                address = (uint)(va - current.ImageBase);
            }
            else return match.Value;

            if (current.FindStringLiteral(address) is { } literalValue) return literalValue;
            if (LocalSymbolName(address) is { } alias) return alias;
            if (!generated) return match.Value;
            var displayName = locals?.GetValueOrDefault(match.Value) ?? current.FindVerifiedSymbolName(address);
            if (displayName == null || !VerifiedCppName.IsMatch(displayName)) return match.Value;
            string[] pieces = displayName.Split(['.', ':'], StringSplitOptions.RemoveEmptyEntries);
            string shown = string.Join("::", pieces.TakeLast(2));
            RememberSymbol(shown, address);
            if (shown != pieces[^1]) RememberSymbol(pieces[^1], address);
            return shown;
        });
        return CppRenameScope.ApplyAliases(displayed, userLocals).Split('\n');

        void RememberSymbol(string name, uint address)
        {
            if (!ambiguousCppNames.Contains(name) && !generatedCppNames.TryAdd(name, address) && generatedCppNames[name] != address)
            {
                generatedCppNames.Remove(name);
                ambiguousCppNames.Add(name);
            }
        }
    }

    private uint? AddressForCodeOperation(CppCodeEditor? editor = null, bool useDirectory = false, bool rename = false)
    {
        if (useDirectory) return FunctionList.SelectedItem is FunctionChoice choice
            ? choice.NeedsReview ? null : choice.Rva : analysis?.Entry.Rva;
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
        if (AssemblyRows.SelectedItem is AssemblyRow { IsInstruction: false } data)
            return data.ImageRow?.FunctionDeclaration?.Rva ?? (!rename ? data.ImageRow?.Rva : null);
        if (AssemblyRows.SelectedItem is AssemblyRow row)
            return AddressFromInstruction(row.Instruction) ?? (rename ? analysis?.Entry.Rva : row.Instruction.Rva);
        return analysis?.Entry.Rva;
    }

    private uint? CppAddressAtCaret(CppCodeEditor editor, int line)
    {
        var documentLine = editor.Document.GetLineByNumber(line + 1);
        string text = editor.Document.GetText(documentLine);
        int column = editor.CaretOffset - documentLine.Offset;
        if ((TokenAt(line, column, text) ?? TokenAt(line, column - 1, text)) is { } token && TryCppSymbol(token, out uint target))
            return target;
        foreach (Match match in CppSymbols.Matches(text))
        {
            var name = match.Groups["name"];
            if (!name.Success || column < name.Index || column > name.Index + name.Length) continue;
            if (TryCppSymbol(name.Value, out uint rva)) return rva;
            if (IsFollowingCall(text, name) && FindUniqueCuratedFunction(name.Value) is { } function) return function.Rva;
        }
        return null;
    }

    private static (int FirstLine, int LastLine, int LastColumn)? FindCppDeclaration(CppCodeEditor editor)
    {
        int firstLine = -1;
        for (var match = CppSymbols.Match(editor.Text); match.Success; match = match.NextMatch())
        {
            if (firstLine < 0 && match.Groups["name"].Success)
                firstLine = editor.Document.GetLineByOffset(match.Index).LineNumber - 1;
            if (!match.Groups["brace"].Success) continue;
            var line = editor.Document.GetLineByOffset(match.Index);
            return firstLine < 0 ? null : (firstLine, line.LineNumber - 1, match.Index - line.Offset);
        }
        return null;
    }

    private void JumpToFunctionOrFindReferences(CppCodeEditor? editor, bool useDirectory)
    {
        if (useDirectory)
        {
            ShowAddressReferences(AddressForCodeOperation(useDirectory: true));
            return;
        }
        if (editor == null)
        {
            if (AssemblyRows.SelectedItem is AssemblyRow { Instruction: { Flow: "Call", TargetRva: { } target } } &&
                index?.IsExecutableRva(target) == true)
                FollowAddress(target);
            else
                ShowAddressReferences(AddressForCodeOperation());
            return;
        }

        if (analysis is not { } active || cppDocument is not { } document) return;
        int line = editor.CaretLine;
        int column = editor.TextArea.Caret.Column - 1;
        if (document.Declaration is { } declaration && line >= declaration.FirstLine &&
            (line < declaration.LastLine || line == declaration.LastLine &&
                (editor.OriginalNumberLocation(line, column)?.Column ?? column) < declaration.LastColumn))
        {
            ShowAddressReferences(active.Entry.Rva);
            return;
        }
        if (editor.CodeLine(line) is not { } text) return;
        var token = TokenAt(line, column, text) ?? TokenAt(line, column - 1, text);
        if (token == null || column > token.Word.Index + token.Word.Length ||
            column < token.Word.Index + token.Name.Length - token.Leaf.Length || !IsFollowingCall(text, token.Word)) return;
        if (FindCppCallTarget(token, document) is not { } address) return;
        if (CppDocumentRequested != null && index is { } current)
        {
            var function = current.FindFunction(address);
            CppDocumentRequested.Invoke(function?.Rva ?? address, null,
                LocalSymbolName(address) ?? function?.Name ?? $"sub_{address:X}", true);
            return;
        }
        FollowCppCaret(editor, document);
        FollowAddress(address, keepCpp: true);
    }

    private uint? FindCppCallTarget(CodeToken token, CppDocument document)
    {
        if (index is not { } current) return null;
        if (TryCppSymbol(token, out uint symbol) && current.IsExecutableRva(symbol)) return symbol;
        foreach (uint anchor in document.Lines[token.Line].Rvas)
            if (InstructionAt(anchor) is { Flow: "Call" or "UnconditionalBranch", TargetRva: { } target } && current.IsExecutableRva(target) &&
                (MatchesName(current.FindVerifiedSymbolName(target)) || current.FindSymbolNames(target).Any(MatchesName)))
                return target;
        return FindUniqueCuratedFunction(token.Leaf) is { } function && MatchesName(function.Name) ? function.Rva : null;

        bool MatchesName(string? name) => name != null && (token.Name == token.Leaf ? Leaf(name) == token.Leaf :
            ("::" + name.Replace(".", "::", StringComparison.Ordinal)).EndsWith("::" + token.Name, StringComparison.Ordinal));
    }

    private ClientFunctionInstruction? InstructionAt(uint rva)
    {
        if (analysis is not { } function) return null;
        int low = 0, high = function.Instructions.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (function.Instructions[mid].Rva < rva) low = mid + 1;
            else high = mid;
        }
        return low < function.Instructions.Count && function.Instructions[low].Rva == rva ? function.Instructions[low] : null;
    }

    private uint? AddressAtInstruction(uint rva)
    {
        return InstructionAt(rva) is { } row ? AddressFromInstruction(row) : null;
    }

    private uint? AddressFromInstruction(ClientFunctionInstruction row)
    {
        if (index is not { } current) return null;
        if (row.TargetRva is { } target && current.ContainsImageAddress(current.ImageBase + target)) return target;
        uint? operand = current.FormatInstruction(row).FirstOrDefault(token => token.AddressRva.HasValue).AddressRva;
        return operand is { } address && current.ContainsImageAddress(current.ImageBase + address) ? address : null;
    }

    private void RenameSelectedSymbol(object sender, RoutedEventArgs e)
    {
        if (assemblyContextRow is { IsInstruction: true } row) RenameAddress(AddressFromInstruction(row.Instruction) ?? analysis?.Entry.Rva);
    }

    private void RenameAddress(uint? address)
    {
        if (address is not { } rva || index == null) return;
        string priorName = LocalSymbolName(rva) ?? index.FindSymbolNames(rva).FirstOrDefault() ??
            (index.FindFunction(rva) is { } entry && entry.Rva == rva ? entry.Name : Hex(rva));
        if (!EditFunctionComment(FunctionCommentAnchor.Symbol(rva), $"RVA {Hex(rva)} · {priorName}", rename: true, defaultText: priorName)) return;
        LoadLocalSymbolNames();
        RefreshRenamedAddresses([rva]);
        RefreshStoredCodeText();
    }

    private void RefreshStoredNotes()
    {
        try
        {
            if (GetFunctionComments()?.Reload() != true) return;
            var previous = localNames;
            LoadLocalSymbolNames();
            uint[] changed = previous.Keys.Union(localNames.Keys)
                .Where(rva => previous.GetValueOrDefault(rva) != LocalSymbolName(rva)).ToArray();
            if (changed.Length != 0) RefreshRenamedAddresses(changed);
            RefreshStoredCodeText();
        }
        catch (Exception error) when (IsCommentFileError(error))
        {
            MainWindow.Notify(this, "读取函数注释失败：" + error.Message);
        }
    }

    private void RefreshRenamedAddresses(IEnumerable<uint> addresses)
    {
        FunctionChoice[]? entries = null;
        foreach (uint rva in addresses)
        {
            UpdateAuxiliarySymbolNames(rva);
            if (FindDirectoryEntry(rva) is { } known && known.Rva == rva)
            {
                var updated = DescribeChoice(known.Directory, known.Entry);
                entries ??= (FunctionChoice[])functions.Clone();
                int position = Array.BinarySearch(entries, known, FunctionAddressComparer);
                if (position >= 0) entries[position] = updated;
                if (ReferenceEquals(selection, known)) selection = updated;
            }
            if (manualChoice is { } manual && manual.Rva == rva)
            {
                manualChoice = DescribeChoice(manual.Directory, manual.Entry);
                if (ReferenceEquals(selection, manual)) selection = manualChoice;
            }
        }
        if (entries != null) functions = entries;
        UpdateFunctionList();
    }

    private void RefreshStoredCodeText()
    {
        if (AssemblyRows.ItemsSource is AssemblyRow[] rows)
            foreach (var row in rows) RefreshRow(row);
        else imageRows?.RefreshSymbols(RefreshRow);
        QueueImageHeaderUpdate();
        if (analysis is not { } active) return;
        RefreshCppSymbols(CppEditor, cppDocument);
        if (currentPage == "calls") PopulateCallRows(active);

        void RefreshRow(AssemblyRow row)
        {
            row.RefreshSymbols();
            row.Comment = row.IsInstruction ? GetAssemblyComment(row.Instruction.Rva) :
                row.ImageRow is { } image ? GetImageDataComment(image) : null;
        }
    }

    private static readonly IComparer<FunctionChoice> FunctionAddressComparer =
        Comparer<FunctionChoice>.Create((a, b) => a.Rva.CompareTo(b.Rva));
}
