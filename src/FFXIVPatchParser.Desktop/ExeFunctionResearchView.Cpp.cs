using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed class CppDocument(IReadOnlyList<ClientDecompiledLine> source, bool reviewed, ClientFunctionDocumentation? documentation)
    {
        private Dictionary<uint, ClientFunctionAnnotation[]>? indexedReferences;
        private ILookup<int, ClientFunctionAnnotation>? referencesByLinkedLine;
        private HashSet<string>? returnedVariables;
        private readonly string[] header = DocumentationLines(documentation);
        private bool MergesSummary { get; } = documentation != null && source.Count > 0 &&
            source[0].Text.TrimStart() is var first && first.StartsWith("//", StringComparison.Ordinal) &&
            first[2..].Trim() == documentation.Summary.Trim() && source[0].Rvas.Count == 0 && source[0].BlockStarts.Count == 0;
        public IReadOnlyList<ClientDecompiledLine> Source { get; } = source;
        public IReadOnlyDictionary<string, string> RowTypes { get; } = FindCppRowTypes(source.Select(line => line.Text));
        public IReadOnlyDictionary<string, string> DisplayRowTypes { get; set; } = new Dictionary<string, string>();
        public Dictionary<CppFieldLookup, CppFieldCard?> FieldCards { get; set; } = [];
        private IReadOnlyList<ClientDecompiledLine>? display;
        public IReadOnlyList<ClientDecompiledLine> Lines => display ??= header.Select(text => new ClientDecompiledLine(text, []))
            .Concat(Source.Skip(MergesSummary ? 1 : 0)).ToArray();
        public int DisplayLine(int sourceLine) => MergesSummary && sourceLine == 0 ? 1 :
            header.Length + sourceLine - (MergesSummary ? 1 : 0);
        public int SourceLine(int displayLine) => displayLine >= header.Length ?
            displayLine - header.Length + (MergesSummary ? 1 : 0) : -1;

        public bool ReturnsVariable(string name)
        {
            returnedVariables ??= FindReturnedVariables(Source.Select(line => line.Text));
            return returnedVariables.Contains(name);
        }

        private static string[] DocumentationLines(ClientFunctionDocumentation? doc)
        {
            if (doc == null) return [];
            var lines = new List<string> { "/**" };
            Append(doc.Summary);
            foreach (var parameter in doc.Parameters)
                Append($"@param {parameter.Name} {parameter.Description}");
            if (!string.IsNullOrWhiteSpace(doc.Returns)) Append("@return " + doc.Returns);
            lines.Add(" */");
            return lines.ToArray();

            void Append(string text)
            {
                foreach (string line in text.Replace("*/", "* /").ReplaceLineEndings("\n").Split('\n'))
                    lines.Add(" * " + line);
            }
        }
        public bool IsReviewed { get; } = reviewed;
        public Dictionary<uint, int> LinkedLines { get; } = [];
        public Dictionary<int, IReadOnlyList<uint>> GameIdRvasByLine { get; } = [];
        public Dictionary<int, string> DefaultComments { get; set; } = [];
        public Dictionary<int, string[]> IdComments { get; set; } = [];
        public (int FirstLine, int LastLine, int LastColumn)? Declaration { get; set; }
        public int HighlightedLine { get; set; } = -1;
        public uint? LinkedInstruction { get; set; }

        public IEnumerable<uint> GameReferenceAnchors(int line) =>
            Lines[line].Rvas.Concat(GameIdRvasByLine.GetValueOrDefault(line) ?? []);

        public IEnumerable<ClientFunctionAnnotation> LinkedGameReferences(int line, Dictionary<uint, ClientFunctionAnnotation[]> references)
        {
            if (!ReferenceEquals(indexedReferences, references))
            {
                referencesByLinkedLine = references.Values.SelectMany(items => items)
                    .Where(reference => LinkedLines.ContainsKey(reference.Rva)).ToLookup(reference => LinkedLines[reference.Rva]);
                indexedReferences = references;
            }
            return referencesByLinkedLine![line];
        }
    }

    private CancellationTokenSource? cppRequest;
    private CancellationTokenSource? cppIdCommentRequest;
    private bool cppAttempted;
    private CppDocument? cppDocument;
    private int? cppReferenceCount;
    private bool focusCppAfterLoad;
    private readonly Dictionary<(string Build, uint Rva, bool Reviewed), Dictionary<(int Line, int Ordinal), CodeNumberRadix>> cppRadices = [];

    private void RefreshCppReferenceLink()
    {
        cppReferenceCount = analysis is { } function && imageListing is { } listing
            ? listing.IncomingReferenceCount(function.Entry.Rva) : null;
        CppEditor.SetReferenceLens(cppReferenceLine, cppReferenceCount);
    }

    private void ClearCppPseudocode()
    {
        cppRequest?.Cancel();
        cppRequest = null;
        cppIdCommentRequest?.Cancel();
        cppAttempted = false;
        cppDocument = null;
        generatedCppNames.Clear();
        ambiguousCppNames.Clear();
        if (CppEditor.Document.TextLength != 0) CppEditor.SetCodeLines([]);
        cppReferenceCount = null;
        SetCppStickyDeclaration(CppEditor, null);
        ClearCppStatus();
    }

    private void LoadCppPseudocode(ClientFunctionAnalysis result)
    {
        if (result.Entry.CppPseudocode.Count == 0) return;
        var lines = result.Entry.CppPseudocode.Select(note =>
            new ClientDecompiledLine(note.Text, note.Rva == 0 ? [] : [note.Rva])).ToList();
        var mapped = lines.SelectMany(line => line.Rvas).ToHashSet();
        foreach (var notes in result.Entry.Pseudocode.Where(note => !string.IsNullOrWhiteSpace(note.Text)).GroupBy(note => note.Rva))
            if (!mapped.Contains(notes.Key))
                lines.Add(new("// " + string.Join(" · ", notes.Select(note => note.Text)), [notes.Key]));
        cppDocument = DisplayCpp(CppEditor, lines, result.Instructions, reviewed: true);
        for (int line = 0; line < result.Entry.CppPseudocode.Count; line++)
            if (result.Entry.CppPseudocode[line].GameIdRvas is { Count: > 0 } references)
                cppDocument.GameIdRvasByLine.Add(cppDocument.DisplayLine(line), references);
        StartCppIdComments(cppDocument);
        ClearCppStatus();
    }

    private void EnsureCppPseudocode()
    {
        if (cppDocument != null || cppAttempted || index is not { } current || analysis is not { } function) return;
        if (function.Entry.CppPseudocode.Count != 0)
        {
            LoadCppPseudocode(function);
            ApplyCppLocation();
            return;
        }
        cppAttempted = true;
        ShowCppStatus("正在反编译当前函数…");
        cppRequest = new CancellationTokenSource();
        Track(DecompileCurrentAsync(current, function, cppRequest));
    }

    private async Task DecompileCurrentAsync(ClientFunctionIndex current, ClientFunctionAnalysis function,
        CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var game = executablePath is { } path ? GameForExecutable(path) : source;
            if (game != null && !string.Equals(executablePath,
                Path.Combine(Path.GetDirectoryName(game.SqPackPath)!, "ffxiv_dx11.exe"), StringComparison.OrdinalIgnoreCase)) game = null;
            var lines = await Task.Run(() => current.DecompileAsync(function.Entry.Rva, game, token), token);
            var expanded = await Task.Run(() => current.WithDecompiledInstructions(function, lines, token), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(analysis, function)) return;
            if (lines.Count == 0)
            {
                ShowCppStatus("反编译器没有生成当前函数的伪代码。");
                return;
            }
            if (!ReferenceEquals(expanded, function))
            {
                var address = CurrentAddress();
                analysis = expanded;
                PopulateAssemblyAndCalls(expanded);
                if (address is { } rva) SelectAssemblyInstruction(rva);
                if (currentPage == "flow") ShowFlow(expanded);
            }
            cppDocument = DisplayCpp(CppEditor, lines, expanded.Instructions);
            StartCppIdComments(cppDocument);
            ClearCppStatus();
            ApplyCppLocation();
            FocusRequestedCppEditor();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                cppAttempted = false;
                ShowCppStatus("反编译失败 · " + ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(cppRequest, request)) cppRequest = null;
            request.Dispose();
        }
    }

    private CppDocument DisplayCpp(CppCodeEditor editor, IReadOnlyList<ClientDecompiledLine> lines,
        IReadOnlyList<ClientFunctionInstruction> instructions, bool reviewed = false)
    {
        var document = new CppDocument(lines, reviewed, analysis?.Entry.FunctionDocumentation);
        var anchors = new Dictionary<uint, int>();
        for (int i = 0; i < lines.Count; i++)
            foreach (var rva in lines[i].Rvas) anchors.TryAdd(rva, document.DisplayLine(i));

        foreach (var (rva, line) in anchors) document.LinkedLines[rva] = line;
        if (instructions.Count > 0)
        {
            var sorted = instructions.OrderBy(instruction => instruction.Rva).ToArray();
            int position = 0;
            // 仅沿同一个基本块使用前一条已映射语句，避免跳到其他分支。
            foreach (var block in GetFlowBlocks(sorted))
            {
                int lastLine = -1;
                while (position < sorted.Length && sorted[position].Rva <= block.Last.Rva)
                {
                    uint rva = sorted[position++].Rva;
                    if (anchors.TryGetValue(rva, out int line)) lastLine = line;
                    else if (lastLine >= 0) document.LinkedLines.TryAdd(rva, lastLine);
                }
            }
        }

        SetCppDocumentText(editor, document);
        AttachCppEditorCommands(editor);
        return document;
    }

    private void SetCppDocumentText(CppCodeEditor editor, CppDocument document)
    {
        var displayLines = CppDisplayLines(document.Lines, !document.IsReviewed);
        CppCodeEditor.FormatFunctionIndentation(displayLines);
        document.DisplayRowTypes = FindCppRowTypes(displayLines);
        var defaults = editor.SetCodeLines(displayLines, index is { } current ? current.ContainsImageAddress : null,
            CppCodeEditor.GeneratedIndentSize);
        document.Declaration = FindCppDeclaration(editor);
        var stickyDeclaration = document.Declaration;
        if (index != null && analysis != null &&
            cppRadices.TryGetValue((index.Sha256, analysis.Entry.Rva, document.IsReviewed), out var saved))
        {
            editor.RestoreRadices(saved);
            stickyDeclaration = FindCppDeclaration(editor);
        }
        if (analysis is { } active && !document.IsReviewed)
        {
            var notes = active.Entry.Pseudocode.Where(note => note.Comment.Length != 0).ToLookup(note => note.Rva);
            for (int line = 0; line < document.Lines.Count; line++)
            {
                var comments = document.Lines[line].Rvas.SelectMany(rva => notes[rva]).Select(note => note.Comment).Distinct();
                AppendDefault(line, string.Join(" ", comments));
            }
        }
        else if (analysis is { } reviewed)
        {
            foreach (var notes in reviewed.Entry.Pseudocode.Where(note => !string.IsNullOrWhiteSpace(note.Text)).GroupBy(note => note.Rva))
            {
                if (!document.LinkedLines.TryGetValue(notes.Key, out int line)) continue;
                string evidence = string.Join(" · ", notes.Select(note => note.Text));
                if (document.Lines[line].Text == "// " + evidence) continue;
                AppendDefault(line, evidence);
            }
            for (int line = 0; line < reviewed.Entry.CppPseudocode.Count; line++)
                AppendDefault(document.DisplayLine(line), reviewed.Entry.CppPseudocode[line].Comment);
        }
        document.DefaultComments = defaults;
        ApplyCppComments(editor, document);
        SetCppStickyDeclaration(editor, stickyDeclaration);

        void AppendDefault(int line, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (defaults.TryGetValue(line, out string? previous) && previous != text)
                defaults[line] = previous + " · " + text;
            else defaults[line] = text;
        }
    }

    private void ApplyCppComments(CppCodeEditor editor, CppDocument document)
    {
        var comments = document.DefaultComments.Keys.Union(document.IdComments.Keys)
            .ToDictionary(line => line, line => CppDefaultComment(document, line)!);
        foreach (var (line, note) in GetCppLineComments(document.IsReviewed, document.Source))
            comments[document.DisplayLine(line)] = note;
        editor.SetLineComments(comments);
    }

    private static string? CppDefaultComment(CppDocument document, int line)
    {
        var note = document.DefaultComments.GetValueOrDefault(line);
        if (!document.IdComments.TryGetValue(line, out var ids)) return note;
        string addition = string.Join(" · ", NewCppIdComments(note, ids));
        return addition.Length == 0 ? note : note == null ? addition : note + " · " + addition;
    }

    private void StartCppIdComments(CppDocument document)
    {
        cppIdCommentRequest?.Cancel();
        cppIdCommentRequest = new CancellationTokenSource();
        Track(LoadCppIdCommentsAsync(document, cppIdCommentRequest));
    }

    private async Task LoadCppIdCommentsAsync(CppDocument document, CancellationTokenSource request)
    {
        var token = request.Token;
        var baseline = referenceCardSource;
        var game = source;
        var side = executablePath is { } path ? GameForExecutable(path) : game;
        var function = CurrentCppFunctionName;
        var lines = document.Lines;
        var curated = (analysis?.Entry.Annotations ?? []).ToLookup(reference => reference.Rva);
        var resolved = instructionReferences;
        try
        {
            var (comments, fields) = await Task.Run(() =>
            {
                var comments = new Dictionary<int, string[]>();
                var fields = new Dictionary<CppFieldLookup, CppFieldCard?>();
                var labels = new Dictionary<(string Kind, uint Id), string>();
                for (int line = 0; line < lines.Count; line++)
                {
                    token.ThrowIfCancellationRequested();
                    if (document.SourceLine(line) < 0) continue;
                    string[] ids = ReadCppIdComments(lines[line].Text, document.IsReviewed, function,
                        PrecedingCppCode(line, row => lines[row].Text), baseline, side, labels,
                        document.GameReferenceAnchors(line).Distinct().SelectMany(rva =>
                            resolved?.GetValueOrDefault(rva) ?? curated[rva]), document.RowTypes, fields);
                    if (ids.Length > 0) comments[line] = ids;
                }
                return (comments, fields);
            }, token);
            if (token.IsCancellationRequested || stopped || cppDocument != document || !ReferenceEquals(source, game) ||
                !ReferenceEquals(referenceCardSource, baseline)) return;
            document.IdComments = comments;
            document.FieldCards = fields;
            ApplyCppComments(CppEditor, document);
            if (fields.Count > 0 && CppEditor.IsMouseOver && Mouse.LeftButton != MouseButtonState.Pressed)
                ShowCodeHelpUnderPointer(CppEditor, Mouse.DirectlyOver);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(cppIdCommentRequest, request)) cppIdCommentRequest = null;
            request.Dispose();
        }
    }

    private void RefreshCppSymbols(CppCodeEditor editor, CppDocument? document)
    {
        if (document == null) return;
        int line = editor.TextArea.Caret.Line;
        int column = editor.TextArea.Caret.Column;
        SetCppDocumentText(editor, document);
        editor.SetLinkedLine(document.HighlightedLine);
        if (line > 0 && line <= editor.Document.LineCount)
        {
            var text = editor.Document.GetLineByNumber(line);
            editor.CaretOffset = text.Offset + Math.Min(text.Length, Math.Max(0, column - 1));
        }
    }

    private void AttachCppEditorCommands(CppCodeEditor editor)
    {
        if (editor.ContextMenu != null) return;
        int contextLine = -1;
        var edit = new MenuItem { Header = "编辑本行注释…", InputGestureText = "/" };
        edit.Click += (_, _) => EditCppCommentAt(editor, contextLine);
        var menu = new ContextMenu();
        var pointerMenu = new MenuItem { Visibility = Visibility.Collapsed };
        uint? pointerTarget = null;
        pointerMenu.Click += (_, _) =>
        {
            if (pointerTarget is uint target) FollowAddress(target);
        };
        var references = new MenuItem { Header = "查看引用…", InputGestureText = "X" };
        references.Click += (_, _) => ShowAddressReferences(MenuAddress(), new(CppLine: contextLine));
        var rename = new MenuItem { Header = "重命名符号…", InputGestureText = "N" };
        CppRenameCommand? renameTarget = null;
        rename.Click += (_, _) => RenameCppTarget(editor, renameTarget);
        var dataMenu = new MenuItem { Header = "打开 ULD 详情", Visibility = Visibility.Collapsed };
        ClientStructDefinition? typeTarget = null;
        var typeMenu = new MenuItem { Header = "打开类型定义", Visibility = Visibility.Collapsed };
        typeMenu.Click += (_, _) => { if (typeTarget != null) ClientTypeRequested?.Invoke(typeTarget); };
        var tableMenu = new MenuItem { Visibility = Visibility.Collapsed };
        ExeTableReference? tableTarget = null;
        tableMenu.Click += (_, _) =>
        {
            if (tableTarget is { } target) TableNavigateRequested?.Invoke(this, target);
        };
        MenuItem[] radixItems = [];
        menu.Items.Add(pointerMenu);
        menu.Items.Add(references);
        menu.Items.Add(rename);
        menu.Items.Add(edit);
        menu.Items.Add(dataMenu);
        menu.Items.Add(tableMenu);
        menu.Items.Add(typeMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = editor.TextArea });
        menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll, CommandTarget = editor.TextArea });
        editor.ContextMenu = menu;
        editor.ContextMenuOpening += (sender, args) =>
        {
            bool fromKeyboard = args.CursorLeft < 0;
            contextLine = fromKeyboard ? editor.CaretLine : editor.GetLineFromPoint(Mouse.GetPosition(editor));
            int column = fromKeyboard ? editor.TextArea.Caret.Column - 1 : -1;
            if (!fromKeyboard && editor.TryCodeLocation(Mouse.GetPosition(editor.TextArea.TextView), out int row, out int col, out _))
            {
                contextLine = row;
                column = col;
            }
            var token = editor.CodeLine(contextLine) is { } text ? TokenAt(contextLine, column, text) : null;
            foreach (var item in radixItems) menu.Items.Remove(item);
            radixItems = [];
            var number = editor.NumberAt(contextLine, column);
            pointerTarget = CppPointerTarget(token, number);
            pointerMenu.Visibility = pointerTarget.HasValue ? Visibility.Visible : Visibility.Collapsed;
            pointerMenu.Header = pointerTarget is uint address ? $"转到汇编地址 0x{index!.ImageBase + address:X}" : null;
            if (number != null)
            {
                int line = contextLine;
                var document = cppDocument;
                radixItems = CodeNumberRadixMenu.CreateItems(number.ByteWidth, number.Preview, radix =>
                {
                    if (index == null || analysis == null || document == null || document != cppDocument) return;
                    int ordinal = editor.NumberOrdinal(line, number);
                    if (ordinal < 0) return;
                    var key = (index.Sha256, analysis.Entry.Rva, document.IsReviewed);
                    if (!cppRadices.TryGetValue(key, out var saved)) cppRadices.Add(key, saved = []);
                    saved[(line, ordinal)] = radix;
                    editor.ChangeRadix(line, number, radix);
                    SetCppStickyDeclaration(editor, FindCppDeclaration(editor));
                });
                radixItems = ComparisonActionCards.AddIdMenu(radixItems, number, editor, () => (referenceCardSource, source));
                for (int i = 0; i < radixItems.Length; i++) menu.Items.Insert(i, radixItems[i]);
            }
            renameTarget = CppRenameAt(editor, contextLine, column, fromKeyboard);
            rename.IsEnabled = renameTarget.HasValue;
            rename.Header = renameTarget?.Local != null ? "重命名局部变量…" : "重命名符号…";
            references.IsEnabled = contextLine >= 0;
            edit.IsEnabled = contextLine >= 0 && cppDocument?.SourceLine(contextLine) >= 0;
            var semantic = token == null ? null : SemanticToken(token);
            PopulateGameDataMenu(dataMenu, token != null && semantic?.TryReadId(out _) == true
                ? CppGameReference(token) is { } reference ? [reference] : []
                : CppGameReferencesOnLine(contextLine));
            typeTarget = token == null ? null : ClientTypeAt(token);
            typeMenu.Visibility = typeTarget == null ? Visibility.Collapsed : Visibility.Visible;
            tableTarget = token == null ? null : CppTableReference(token);
            tableMenu.Visibility = tableTarget != null ? Visibility.Visible : Visibility.Collapsed;
            tableMenu.Header = tableTarget is { } table ? $"转到 {table.Sheet} 表" : null;
        };

        IReadOnlyList<uint> LineAddresses()
        {
            var document = cppDocument;
            return document != null && (uint)contextLine < (uint)document.Lines.Count
                ? document.Lines[contextLine].Rvas.Concat(document.GameIdRvasByLine.GetValueOrDefault(contextLine) ?? []).ToArray() : [];
        }

        uint? MenuAddress()
        {
            var addresses = LineAddresses();
            return contextLine == editor.CaretLine || addresses.Count == 0 ? AddressForCodeOperation(editor)
                : AddressAtInstruction(addresses[0]) ?? addresses[0];
        }
    }

    private readonly record struct CppRenameCommand(uint Function, uint? Symbol, string? Local = null, CppRenameScope? Scope = null);

    private CppRenameCommand? CppRenameAt(CppCodeEditor editor, int row, int column, bool includeEnd)
    {
        if (analysis is not { } active || cppDocument is not { } document ||
            CppRenameScope.Find(editor, row, column, includeEnd, out var scope) is not { } target) return null;
        uint function = active.Entry.Rva;
        if (target.IsFunctionDeclaration) return new(function, function);
        if (target.IsLocal) return new(function, null, target.Name, scope);
        if (editor.CodeLine(row) is not { } text) return null;
        var token = TokenAt(row, column, text) ?? (includeEnd ? TokenAt(row, column - 1, text) : null);
        if (token == null) return null;
        if (TryCppSymbol(token, out uint symbol)) return new(function, symbol);
        return target.IsCall && FindCppCallTarget(token, document) is uint callee ? new(function, callee) : null;
    }

    private void RenameCppTarget(CppCodeEditor editor, CppRenameCommand? command)
    {
        if (command is not { } target || analysis?.Entry.Rva != target.Function) return;
        if (target.Symbol is uint address) RenameAddress(address);
        else if (target.Local is { } name && target.Scope is { } scope && GetFunctionComments(retry: true) is { } store &&
            EditCppLocalName(this, store, target.Function, name, scope))
            RefreshCppSymbols(editor, cppDocument);
    }

    private uint? CppPointerTarget(CodeToken? token, CppNumber? number)
    {
        if (index is not { } current || cppDocument is not { IsReviewed: false } document ||
            token == null || document.SourceLine(token.Line) < 0) return null;
        if (number != null)
        {
            if (number.IsNegative || number.IsFloating ||
                !current.ContainsImageAddress(number.Magnitude)) return null;
            return (uint)(number.Magnitude - current.ImageBase);
        }
        return TryCppSymbol(token, out uint symbol) && current.ContainsImageAddress(current.ImageBase + symbol) ? symbol : null;
    }

    private void EditCppCommentAt(CppCodeEditor editor, int line)
    {
        var document = cppDocument;
        if (document == null || line < 0 || line >= document.Lines.Count) return;
        int sourceLine = document.SourceLine(line);
        if (sourceLine >= 0 && EditCppComment(document.IsReviewed, sourceLine, document.Source[sourceLine], CppDefaultComment(document, line)))
            ApplyCppComments(editor, document);
    }

    private void ShowCppStatus(string text)
    {
        CppStatus.Text = text;
        CppStatus.Visibility = Visibility.Visible;
        CppEditor.Visibility = Visibility.Collapsed;
    }

    private void ClearCppStatus()
    {
        CppStatus.Text = "";
        CppStatus.Visibility = Visibility.Collapsed;
        CppEditor.Visibility = Visibility.Visible;
        if (CppEditor.Document.TextLength != 0 && pendingCppView is { } restore)
        {
            pendingCppView = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, restore);
        }
    }

    private void ShowCppForInstruction(uint? rva)
    {
        QueueCppSelection(CppEditor, cppDocument, rva);
    }

    private void ApplyCppLocation()
    {
        if (cppDocument is not { } document) return;
        if (cppLocation is not { } target)
        {
            ShowCppForInstruction(CurrentAddress());
            return;
        }
        if (analysis?.Entry.Rva != target.Function) return;
        int line = document.Declaration?.FirstLine ?? 0;
        document.LinkedInstruction = null;
        if (target.Instruction is uint rva && document.LinkedLines.TryGetValue(rva, out int instructionLine))
        {
            line = instructionLine;
            document.LinkedInstruction = rva;
        }
        document.HighlightedLine = line;
        if (CppEditor.LinkedLine == line) CppEditor.RevealCodeLine(line);
        else CppEditor.SetLinkedLine(line);
    }

    private void QueueCppSelection(CppCodeEditor editor, CppDocument? document, uint? rva)
    {
        if (document == null) return;
        document.HighlightedLine = rva is { } address && document.LinkedLines.TryGetValue(address, out int line) ? line : -1;
        document.LinkedInstruction = document.HighlightedLine >= 0 ? rva : null;
        if (editor.IsVisible) ApplyCppSelection(editor, document);
    }

    private void CppVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || sender is not CppCodeEditor editor) return;
        var document = cppDocument;
        if (document != null) ApplyCppSelection(editor, document);
    }

    private void ApplyCppSelection(CppCodeEditor editor, CppDocument document)
    {
        int line = document.HighlightedLine;
        if (line == editor.LinkedLine) return;
        if (line < 0) { editor.SetLinkedLine(-1); return; }
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!editor.IsVisible || document.HighlightedLine != line ||
                !ReferenceEquals(cppDocument, document)) return;
            editor.SetLinkedLine(line);
        });
    }

    private void AssemblyVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && AssemblyRows.SelectedItem is AssemblyRow row) ScrollAssemblyRowIntoView(row);
        if (e.NewValue is false) CloseInstructionTooltip();
        QueueImageHeaderUpdate();
    }

    private void CodePageKeyDown(object sender, KeyEventArgs e)
    {
        if (currentPage == "cpp" && CppEditor.IsDocumentFindFocused) return;
        if (HandleWorkspaceKey(sender, e)) return;
        TryHandleCodeTab(e);
    }

    internal bool TryHandleCodeTab(KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Tab || e.KeyboardDevice.Modifiers != ModifierKeys.None || !IsVisible ||
            currentPage is not ("cpp" or "assembly") || CppEditor.IsDocumentFindFocused ||
            e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase or ComboBox) return false;
        return e.Handled = e.IsRepeat || SwitchCodeView();
    }

    private bool SwitchCodeView()
    {
        if (currentPage == "assembly")
        {
            if (imageRows is { Count: > 0 } rows)
            {
                var row = AssemblyRows.SelectedItem as AssemblyRow ?? rows.RowAt(Math.Clamp(imageTopRow, 0, rows.Count - 1));
                if (AssemblyCodeAddress(row) is not uint address) return false;
                var region = imageListing?.FindFunctionRegion(row.SourceImageIndex);
                uint entry = row.ImageRow?.FunctionDeclaration?.Rva ?? region?.Rva ?? FindDirectoryEntry(address)?.Rva ?? address;
                uint? instruction = row.IsInstruction && AssemblyRows.IsKeyboardFocusWithin ? address : null;
                OpenCpp(entry, instruction, FindDirectoryEntry(entry)?.Name);
                return true;
            }
            if (analysis is not { } active) return false;
            OpenCpp(active.Entry.Rva, AssemblyRows.IsKeyboardFocusWithin ? CurrentAddress() : null, active.Entry.Name);
            return true;
        }
        if (currentPage != "cpp" || CurrentCppNavigation() is not { } location) return false;
        uint? anchor = CppEditor.TextArea.IsKeyboardFocusWithin ? location.Instruction : null;
        if (anchor is uint rva && ImageDocumentRequested is { } openImage)
            openImage(rva, null);
        else if (anchor == null && AssemblyDeclarationRequested is { } openDeclaration)
            openDeclaration(location.Function);
        else if (imageRows != null)
        {
            OpenImageLocation(new(anchor ?? location.Function)
                { SectionHeader = anchor == null ? false : null, Alignment = ImageAlignment.UpperViewport });
        }
        else
        {
            SelectPage("assembly");
            SelectAssemblyInstruction(anchor ?? location.Function);
        }
        if (AssemblyRows.IsVisible) AssemblyRows.Focus();
        return true;

        void OpenCpp(uint function, uint? instruction, string? name)
        {
            if (CppDocumentRequested is { } open)
                open(function, instruction, LocalSymbolName(function) ?? name ?? $"sub_{function:X}", true);
            else
            {
                OpenCppDocument(function, instruction);
                FocusCppCode();
            }
        }
    }

    internal (uint Function, uint? Instruction)? CurrentCppNavigation()
    {
        uint? function = cppLocation?.Function ?? analysis?.Entry.Rva;
        if (currentPage != "cpp" || function is not uint entry) return null;
        if (cppDocument is not { } document || analysis?.Entry.Rva != entry) return cppLocation;
        int line = CppEditor.CaretLine;
        if (line == document.HighlightedLine && document.LinkedInstruction is uint instruction) return (entry, instruction);
        if ((uint)line < (uint)document.Lines.Count &&
            (document.Declaration is not { } declaration || line > declaration.LastLine))
            foreach (uint rva in document.Lines[line].Rvas)
                if (InstructionAt(rva) != null) return (entry, rva);
        return (entry, null);
    }

    private void FocusCppCode()
    {
        focusCppAfterLoad = !CppEditor.IsVisible;
        if (focusCppAfterLoad) CppPage.Focus();
        else CppEditor.TextArea.Focus();
    }

    internal void FocusCppTab()
    {
        focusCppAfterLoad = false;
        CppPage.Focus();
    }

    private void FocusRequestedCppEditor()
    {
        if (!focusCppAfterLoad || !CppEditor.IsVisible) return;
        focusCppAfterLoad = false;
        if (CppPage.IsKeyboardFocusWithin) CppEditor.TextArea.Focus();
    }

    private void FollowCppCaret(CppCodeEditor editor, CppDocument? document)
    {
        if (document == null) return;
        int line = editor.CaretLine;
        if (line < 0 || line >= document.Lines.Count || line == document.HighlightedLine) return;
        foreach (var address in document.Lines[line].Rvas)
        {
            if (!SelectAssemblyInstruction(address)) continue;
            break;
        }
    }
}
