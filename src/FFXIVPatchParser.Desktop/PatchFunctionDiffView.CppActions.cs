using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class PatchFunctionDiffView
{
    internal bool TryOpenCppFind()
    {
        if (!IsVisible || !CppDiff.IsVisible) return false;
        return (BeforeCpp.IsKeyboardFocusWithin ? BeforeCpp : AfterCpp).TryOpenDocumentFind();
    }

    private static string? InlineComment(string text) => CppRenameScope.Tokens.Matches(text)
        .FirstOrDefault(match => match.Value.StartsWith("//", StringComparison.Ordinal))?.Value[2..].Trim();
    private static CppRevisionLine WithDefaultComments(CppRevisionLine line, IEnumerable<string> comments,
        IEnumerable<string> generated)
    {
        string? existing = InlineComment(line.Text);
        var manual = comments.Where(note => !string.IsNullOrWhiteSpace(note) && note != existing).Distinct().ToArray();
        string noted = string.Join(" · ", manual.Prepend(existing).Where(note => !string.IsNullOrEmpty(note)));
        string addition = string.Join(" · ", manual.Concat(ExeFunctionResearchView.NewCppIdComments(noted, generated)).Distinct());
        if (addition.Length == 0) return line with { DefaultComment = existing };
        return line with
        {
            Text = line.Text + (existing == null ? "  // " : " · ") + addition,
            DefaultComment = string.IsNullOrEmpty(existing) ? addition : existing + " · " + addition
        };
    }
    private static FunctionCommentAnchor Anchor(CppRevision revision, uint function, CppRevisionLine line) =>
        FunctionCommentAnchor.Cpp(revision.Reviewed, function, line.SourceIndex, line.Source);

    private static uint? CppTarget(ClientFunctionIndex index, string token)
    {
        int prefix = token.StartsWith("func_0x", StringComparison.OrdinalIgnoreCase) ? 7
            : token.StartsWith("FUN_", StringComparison.OrdinalIgnoreCase) ? 4
            : token.StartsWith("DAT_", StringComparison.OrdinalIgnoreCase) ? 4
            : token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        if (prefix == 0 || !ulong.TryParse(token.AsSpan(prefix), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong va) ||
            !index.ContainsImageAddress(va) || va < index.ImageBase || va - index.ImageBase > uint.MaxValue) return null;
        return (uint)(va - index.ImageBase);
    }

    private static CppRevision ApplyCppEdits(CppRevision revision, ClientFunctionIndex index, uint? function,
        IReadOnlyDictionary<uint, string> aliases, FunctionCommentStore? store = null)
    {
        if (function is not uint rva || revision.Lines.Length == 0) return revision;
        try { store ??= FunctionCommentStore.OpenDefault(index.Sha256); }
        catch (Exception error) when (ExeFunctionResearchView.IsCommentFileError(error))
        { System.Diagnostics.Debug.WriteLine(error); }
        var namedCalls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (address, alias) in aliases)
        {
            var entry = index.FindFunction(address);
            if (entry?.Rva != address) continue;
            string name = index.FindVerifiedSymbolName(address) ?? entry.Name;
            string leaf = name[(Math.Max(name.LastIndexOf('.'), name.LastIndexOf(':')) + 1)..];
            if (!index.DirectoryFunctions.Any(other => other.Rva != address &&
                (other.Name == leaf || other.Name.EndsWith("." + leaf, StringComparison.Ordinal))))
                namedCalls.TryAdd(leaf, alias);
        }
        string joined = string.Join('\n', revision.Lines.Select(line => line.Text));
        var scope = aliases.Count > 0 ? new CppRenameScope(joined) : null;
        string renamedSymbols = scope == null ? joined : CppRenameScope.Tokens.Replace(joined, match =>
        {
            if (!match.Groups["identifier"].Success || scope.Find(match.Index, false) is { IsLocal: true }) return match.Value;
            if (CppTarget(index, match.Value) is uint target && aliases.TryGetValue(target, out string? alias)) return alias;
            var prefix = joined.AsSpan(0, match.Index).TrimEnd();
            if (!prefix.EndsWith(".") && !prefix.EndsWith("->") && namedCalls.TryGetValue(match.Value, out alias) &&
                joined.AsSpan(match.Index + match.Length).TrimStart().StartsWith("(")) return alias;
            return match.Value;
        });
        var texts = CppRenameScope.ApplyAliases(renamedSymbols, store?.GetCppLocalNames(rva)).Split('\n');
        return texts.Length == revision.Lines.Length
            ? revision with { Lines = revision.Lines.Select((line, i) =>
            {
                string text = texts[i];
                if (store?.Get(Anchor(revision, rva, line)) is { } comment)
                {
                    var end = CppRenameScope.Tokens.Matches(text).FirstOrDefault(match => match.Value.StartsWith("//", StringComparison.Ordinal));
                    text = (end == null ? text : text[..end.Index]).TrimEnd() + "  // " + comment.ReplaceLineEndings(" ");
                }
                return line with { Text = text };
            }).ToArray() } : revision;
    }

    private void AttachCppActions(CppCodeEditor editor, CppPane pane, bool before)
    {
        InputMethod.SetIsInputMethodEnabled(editor.TextArea, false);
        var menu = editor.ContextMenu ??= new ContextMenu();
        var rename = new MenuItem { Header = "重命名…", InputGestureText = "N" };
        var jump = new MenuItem { Header = "转到 SqPack 代码", InputGestureText = "F12" };
        var references = new MenuItem { Header = "查看引用", InputGestureText = "X" };
        var calls = new MenuItem { Header = "调用关系…" };
        var evidence = new MenuItem { Header = "定位证据…" };
        var branches = new MenuItem { Header = "分支图…" };
        var find = new MenuItem { Header = "查找", InputGestureText = "Ctrl+F" };
        var comment = new MenuItem { Header = "编辑本行注释…", InputGestureText = "/" };
        menu.Items.Add(new Separator());
        menu.Items.Add(rename);
        menu.Items.Add(jump);
        menu.Items.Add(references);
        menu.Items.Add(calls);
        menu.Items.Add(evidence);
        menu.Items.Add(branches);
        menu.Items.Add(find);
        menu.Items.Add(comment);
        (int Row, int Column) selected = default;
        var addresses = new MenuItem { Header = "EXE 地址与搜索" };
        AddAddressCommand("转到地址…", "G", PatchCodeAction.GoToAddress);
        AddAddressCommand("查找签名…", "Alt+B", PatchCodeAction.SearchSignature);
        AddAddressCommand("查找文本…", "Alt+T", PatchCodeAction.SearchText);
        AddAddressCommand("查找数值…", "Alt+I", PatchCodeAction.SearchValue);
        menu.Items.Add(addresses);
        var items = Array.Empty<MenuItem>();
        (uint Function, uint? Symbol, string? Local, CppRenameScope? Scope)? renameTarget = null;
        editor.ContextMenuOpening += (sender, e) =>
        {
            selected = e.CursorLeft < 0 ? (editor.CaretLine, editor.TextArea.Caret.Column - 1)
                : editor.TryCodeLocation(Mouse.GetPosition(editor.TextArea.TextView), out int row, out int column, out _) ? (row, column) : (-1, -1);
            foreach (var item in items) menu.Items.Remove(item);
            items = [];
            if (editor.NumberAt(selected.Row, selected.Column) is { } number)
            {
                int line = selected.Row;
                items = CodeNumberRadixMenu.CreateItems(number.ByteWidth, number.Preview, radix => editor.ChangeRadix(line, number, radix));
                items = ComparisonActionCards.AddIdMenu(items, number, editor, () => ComparisonCardSources(before));
                for (int i = 0; i < items.Length; i++) menu.Items.Insert(i, items[i]);
            }
            renameTarget = RenameAt(selected, e.CursorLeft < 0);
            rename.IsEnabled = renameTarget.HasValue;
            rename.Header = renameTarget?.Local != null ? "重命名局部变量…" : "重命名符号…";
            jump.IsEnabled = references.IsEnabled = Target(selected) != null;
            calls.IsEnabled = evidence.IsEnabled = branches.IsEnabled = FunctionAddress() != null;
            comment.IsEnabled = FunctionAddress() is uint function && pane.CommentAt(selected.Row, function).HasValue;
        };
        rename.Click += (_, _) => Rename(renameTarget);
        jump.Click += (_, _) => Open(selected, PatchCodeAction.Cpp);
        references.Click += (_, _) => Open(selected, PatchCodeAction.References);
        calls.Click += (_, _) => OpenFunctionTool(PatchCodeAction.Calls);
        evidence.Click += (_, _) => OpenFunctionTool(PatchCodeAction.Evidence);
        branches.Click += (_, _) => OpenFunctionTool(PatchCodeAction.Branches);
        find.Click += (_, _) => editor.TryOpenDocumentFind();
        comment.Click += (_, _) => EditComment(selected.Row);
        editor.PreviewKeyDown += async (_, e) =>
        {
            if (e.Handled || e.OriginalSource is TextBox) return;
            var caret = (editor.CaretLine, editor.TextArea.Caret.Column - 1);
            var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
            if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.T or Key.I or Key.B)
                e.Handled = Open(caret, key switch { Key.T => PatchCodeAction.SearchText, Key.I => PatchCodeAction.SearchValue, _ => PatchCodeAction.SearchSignature });
            else if (Keyboard.Modifiers != ModifierKeys.None) return;
            else if (key == Key.Tab)
            {
                e.Handled = true;
                await SwitchCodeViewAsync(before, pane.AddressAt(caret.Item1) ?? FunctionAddress());
            }
            else if (key == Key.G) e.Handled = Open(caret, PatchCodeAction.GoToAddress);
            else if (key == Key.N) e.Handled = Rename(RenameAt(caret, includeEnd: true));
            else if (key == Key.F12)
                e.Handled = Open(caret, Symbol(caret) == FunctionAddress() ? PatchCodeAction.References : PatchCodeAction.Cpp);
            else if (key == Key.X) e.Handled = Open(caret, PatchCodeAction.References);
            else if (key is Key.OemQuestion or Key.Divide) e.Handled = EditComment(caret.Item1);
        };

        void AddAddressCommand(string label, string gesture, PatchCodeAction action)
        {
            var item = new MenuItem { Header = label, InputGestureText = gesture };
            item.Click += (_, _) => Open(selected, action);
            addresses.Items.Add(item);
        }

        string? Token((int Row, int Column) point)
        {
            if (editor.CodeLine(point.Row) is not { } line) return null;
            if (editor.NumberAt(point.Row, point.Column) is { } number)
                return line.Substring(number.Start, number.Length);
            return CppRenameScope.Tokens.Matches(line).FirstOrDefault(match => match.Groups["identifier"].Success &&
                match.Index <= point.Column && point.Column < match.Index + match.Length)?.Value;
        }

        uint? Symbol((int Row, int Column) point)
        {
            var index = before ? beforeIndex : afterIndex;
            if (index == null || Token(point) is not { } token) return null;
            if (CppTarget(index, token) is uint target) return target;
            foreach (var alias in SymbolAliases(before))
                if (alias.Value == token) return alias.Key;
            if (editor.NumberAt(point.Row, point.Column) is { } number && !number.IsNegative && !number.IsFloating &&
                number.Magnitude >= index.ImageBase && number.Magnitude - index.ImageBase <= uint.MaxValue &&
                index.ContainsImageAddress(number.Magnitude)) return (uint)(number.Magnitude - index.ImageBase);
            if (editor.CodeLine(point.Row) is not { } line) return null;
            int start = point.Column;
            while (start > 0 && (char.IsAsciiLetterOrDigit(line[start - 1]) || line[start - 1] is '_' or ':')) start--;
            int end = start;
            while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] is '_' or ':')) end++;
            if (!line.AsSpan(end).TrimStart().StartsWith("(")) return null;
            string qualified = line[start..end].Replace("::", ".", StringComparison.Ordinal);
            var matches = index.DirectoryFunctions.Where(entry => entry.Name == qualified ||
                entry.Name.EndsWith("." + qualified, StringComparison.Ordinal)).Select(entry => entry.Rva).Distinct().Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        uint? FunctionAddress() => before ? selectedPair?.BeforeRva : selectedPair?.AfterRva;
        uint? Target((int Row, int Column) point) => Symbol(point) ?? pane.AddressAt(point.Row) ?? FunctionAddress();
        void OpenFunctionTool(PatchCodeAction action)
        {
            if (FunctionAddress() is uint function) OpenWorkspaceCode(before, function, action);
        }

        bool Open((int Row, int Column) point, PatchCodeAction action)
        {
            if (Target(point) is not uint target) return false;
            var index = before ? beforeIndex : afterIndex;
            if (action == PatchCodeAction.Cpp && index is { } client && !client.IsExecutableRva(target))
                action = PatchCodeAction.Assembly;
            OpenWorkspaceCode(before, target, action);
            return true;
        }

        bool EditComment(int row)
        {
            var index = before ? beforeIndex : afterIndex;
            if (index == null || FunctionAddress() is not uint function || pane.CommentAt(row, function) is not { } anchor) return false;
            try
            {
                var store = FunctionCommentStore.OpenDefault(index.Sha256);
                if (ExeFunctionResearchView.EditFunctionComment(this, store, anchor, $"C++ · 第 {row + 1} 行",
                    defaultText: pane.DefaultCommentAt(row))) _ = ShowSelectedPairAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { ShowStatus(error.Message); }
            return true;
        }

        (uint Function, uint? Symbol, string? Local, CppRenameScope? Scope)? RenameAt((int Row, int Column) point, bool includeEnd)
        {
            var index = before ? beforeIndex : afterIndex;
            if (index == null || FunctionAddress() is not uint function) return null;
            var token = CppRenameScope.Find(editor, point.Row, point.Column, includeEnd, out var scope);
            if (token is { IsFunctionDeclaration: true }) return (function, function, null, null);
            if (token is { IsLocal: true } local) return (function, null, local.Name, scope);
            uint? symbol = Symbol(point);
            if (symbol == null && token != null && includeEnd && point.Column > 0)
                symbol = Symbol((point.Row, point.Column - 1));
            return symbol is uint target && index.IsExecutableRva(target) ? (function, target, null, null) : null;
        }

        bool Rename((uint Function, uint? Symbol, string? Local, CppRenameScope? Scope)? command)
        {
            var index = before ? beforeIndex : afterIndex;
            if (index == null || command is not { } target || FunctionAddress() != target.Function) return false;
            if (target.Symbol is uint symbol) return RequestSymbolRename(before, symbol);
            if (target.Local is not { } name || target.Scope is not { } scope) return false;
            try
            {
                var store = FunctionCommentStore.OpenDefault(index.Sha256);
                if (ExeFunctionResearchView.EditCppLocalName(this, store, target.Function, name, scope)) _ = ShowSelectedPairAsync();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                ShowStatus(error.Message);
                return true;
            }
        }
    }
}
