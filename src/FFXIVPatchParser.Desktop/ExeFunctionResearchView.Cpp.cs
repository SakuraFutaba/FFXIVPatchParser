using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed class CppDocument(IReadOnlyList<ClientDecompiledLine> lines)
    {
        public IReadOnlyList<ClientDecompiledLine> Lines { get; } = lines;
        public Dictionary<uint, int> LinkedLines { get; } = [];
        public int HighlightedLine { get; set; } = -1;
    }

    private CancellationTokenSource? cppRequest;
    private bool cppAttempted;
    private CppDocument? generatedCpp, reviewedCpp;

    private void ClearCppPseudocode()
    {
        cppRequest?.Cancel();
        cppRequest = null;
        cppAttempted = false;
        generatedCpp = reviewedCpp = null;
        CppEditor.SetCodeLines([]);
        ReviewedCppEditor.SetCodeLines([]);
        ReviewedCppTab.Visibility = Visibility.Collapsed;
        ClearCppStatus();
    }

    private void LoadCppPseudocode(ClientFunctionAnalysis result)
    {
        var lines = result.Entry.CppPseudocode.Select(note =>
            new ClientDecompiledLine(note.Text, note.Rva == 0 ? [] : [note.Rva])).ToList();
        var mapped = lines.SelectMany(line => line.Rvas).ToHashSet();
        foreach (var notes in result.Entry.Pseudocode.GroupBy(note => note.Rva))
            if (!mapped.Contains(notes.Key))
                lines.Add(new("// " + string.Join(" · ", notes.Select(note => note.Text)), [notes.Key]));
        if (lines.Count == 0)
        {
            if (currentPage == "reviewedCpp") SelectPage(CppTab);
            return;
        }
        reviewedCpp = DisplayCpp(ReviewedCppEditor, lines, result.Instructions);
        ReviewedCppTab.Visibility = Visibility.Visible;
    }

    private void EnsureCppPseudocode()
    {
        if (cppAttempted || index is not { } current || analysis is not { } function) return;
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
            var lines = await current.DecompileAsync(function.Entry.Rva, token);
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
            generatedCpp = DisplayCpp(CppEditor, lines, expanded.Instructions);
            ClearCppStatus();
            ShowCppForInstruction(CurrentAddress());
            if (currentPage == "cpp" && CppTab.IsKeyboardFocused) CppEditor.TextArea.Focus();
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
        IReadOnlyList<ClientFunctionInstruction> instructions)
    {
        var document = new CppDocument(lines);
        var anchors = new Dictionary<uint, int>();
        for (int i = 0; i < lines.Count; i++)
            foreach (var rva in lines[i].Rvas) anchors.TryAdd(rva, i);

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

        editor.SetCodeLines(CppDisplayLines(lines), index is { } current ? current.ContainsImageAddress : null);
        ApplyCppComments(editor, document);
        AttachCppEditorCommands(editor);
        return document;
    }

    private void ApplyCppComments(CppCodeEditor editor, CppDocument document)
    {
        bool reviewed = editor == ReviewedCppEditor;
        var comments = GetCppLineComments(reviewed, document.Lines).ToDictionary();
        if (reviewed && analysis is { } active)
            foreach (var notes in active.Entry.Pseudocode.GroupBy(note => note.Rva))
            {
                if (!document.LinkedLines.TryGetValue(notes.Key, out int line)) continue;
                string evidence = string.Join(" · ", notes.Select(note => note.Text));
                if (document.Lines[line].Text == "// " + evidence) continue;
                comments[line] = comments.TryGetValue(line, out string? text) ? evidence + " · " + text : evidence;
            }
        editor.SetLineComments(comments);
    }

    private void RefreshCppSymbols(CppCodeEditor editor, CppDocument? document)
    {
        if (document == null) return;
        int line = editor.TextArea.Caret.Line;
        int column = editor.TextArea.Caret.Column;
        editor.SetCodeLines(CppDisplayLines(document.Lines), index is { } current ? current.ContainsImageAddress : null);
        ApplyCppComments(editor, document);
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
        var edit = new MenuItem { Header = "编辑本行注释…", InputGestureText = ":" };
        edit.Click += (_, _) => EditCppCommentAt(editor, contextLine);
        var menu = new ContextMenu();
        var references = new MenuItem { Header = "查看引用…", InputGestureText = "X" };
        references.Click += (_, _) => ShowAddressReferences(MenuAddress(rename: false));
        var rename = new MenuItem { Header = "重命名符号…", InputGestureText = "N" };
        rename.Click += (_, _) => RenameAddress(MenuAddress(rename: true));
        var dataMenu = new MenuItem { Header = "打开 ULD 详情", Visibility = Visibility.Collapsed };
        menu.Items.Add(references);
        menu.Items.Add(rename);
        menu.Items.Add(edit);
        menu.Items.Add(dataMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = editor.TextArea });
        menu.Items.Add(new MenuItem { Header = "全选", Command = ApplicationCommands.SelectAll, CommandTarget = editor.TextArea });
        editor.ContextMenu = menu;
        editor.ContextMenuOpening += (_, args) =>
        {
            contextLine = args.CursorLeft < 0 ? editor.CaretLine : editor.GetLineFromPoint(Mouse.GetPosition(editor));
            edit.IsEnabled = references.IsEnabled = rename.IsEnabled = contextLine >= 0;
            PopulateGameDataMenu(dataMenu, LineAddresses());
        };

        IReadOnlyList<uint> LineAddresses()
        {
            var document = editor == ReviewedCppEditor ? reviewedCpp : generatedCpp;
            return document != null && (uint)contextLine < (uint)document.Lines.Count ? document.Lines[contextLine].Rvas : [];
        }

        uint? MenuAddress(bool rename)
        {
            var addresses = LineAddresses();
            return contextLine == editor.CaretLine || addresses.Count == 0 ? AddressForCodeOperation(editor, rename: rename)
                : AddressAtInstruction(addresses[0]) ?? (rename ? analysis?.Entry.Rva : addresses[0]);
        }
    }

    private void EditCppCommentAt(CppCodeEditor editor, int line)
    {
        bool reviewed = editor == ReviewedCppEditor;
        var document = reviewed ? reviewedCpp : generatedCpp;
        if (document == null || line < 0 || line >= document.Lines.Count) return;
        if (EditCppComment(reviewed, line, document.Lines[line]))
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
    }

    private void ShowCppForInstruction(uint? rva)
    {
        QueueCppSelection(CppEditor, generatedCpp, rva);
        QueueCppSelection(ReviewedCppEditor, reviewedCpp, rva);
    }

    private void QueueCppSelection(CppCodeEditor editor, CppDocument? document, uint? rva)
    {
        if (document == null) return;
        document.HighlightedLine = rva is { } address && document.LinkedLines.TryGetValue(address, out int line) ? line : -1;
        if (editor.IsVisible) ApplyCppSelection(editor, document);
    }

    private void CppVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || sender is not CppCodeEditor editor) return;
        var document = editor == CppEditor ? generatedCpp : reviewedCpp;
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
                !ReferenceEquals(editor == CppEditor ? generatedCpp : reviewedCpp, document)) return;
            editor.SetLinkedLine(line);
        });
    }

    private void AssemblyVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && AssemblyRows.SelectedItem is { } item) AssemblyRows.ScrollIntoView(item);
        if (e.NewValue is false) CloseInstructionTooltip();
    }

    private void CodePageKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleWorkspaceKey(sender, e)) return;
        if (e.Key != Key.Tab || Keyboard.Modifiers != ModifierKeys.None || analysis == null) return;
        if (currentPage == "assembly")
        {
            e.Handled = true;
            SelectPage(CppTab);
            if (CppEditor.IsVisible) CppEditor.TextArea.Focus();
            else CppTab.Focus();
        }
        else if (currentPage is "cpp" or "reviewedCpp")
        {
            e.Handled = true;
            FollowVisibleCppCaret();
            SelectPage(AssemblyTab);
            AssemblyRows.Focus();
        }
    }

    private void FollowVisibleCppCaret()
    {
        if (currentPage == "cpp") FollowCppCaret(CppEditor, generatedCpp);
        else if (currentPage == "reviewedCpp") FollowCppCaret(ReviewedCppEditor, reviewedCpp);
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
