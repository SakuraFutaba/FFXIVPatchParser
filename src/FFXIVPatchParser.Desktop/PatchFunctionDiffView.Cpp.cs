using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public partial class PatchFunctionDiffView
{
    private sealed record CppRevisionLine(string Text, uint? Address, ClientFunctionAnnotation[] References,
        ClientDecompiledLine Source, int SourceIndex)
    {
        internal string? DefaultComment { get; init; }
    }
    private sealed record CppRevision(string Name, CppRevisionLine[] Lines, bool Reviewed, string? Status);
    private readonly record struct CppPaneRow(int Number, bool Changed, ClientCppDiff.Span[] Spans);

    private CppPane beforePane = null!, afterPane = null!;
    private CppOverview overview = null!;
    private bool synchronizingCpp;

    private void InitializeCppDiff()
    {
        beforePane = new(BeforeCpp, before: true);
        afterPane = new(AfterCpp, before: false);
        overview = new(AfterCpp);
        OverviewHost.Child = overview;
        ComparisonActionCards.Attach(BeforeCpp, () => ComparisonCardSources(true), beforePane.ReferenceAt, beforePane.FieldAt);
        ComparisonActionCards.Attach(AfterCpp, () => ComparisonCardSources(false), afterPane.ReferenceAt, afterPane.FieldAt);
        AttachCppActions(BeforeCpp, beforePane, true);
        AttachCppActions(AfterCpp, afterPane, false);
        AttachAddressNavigation(BeforeCpp, beforePane, true);
        AttachAddressNavigation(AfterCpp, afterPane, false);
        ConnectScroll(BeforeCpp, AfterCpp);
        ConnectScroll(AfterCpp, BeforeCpp);

        void ConnectScroll(CppCodeEditor source, CppCodeEditor target)
        {
            source.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
            {
                if (synchronizingCpp || !CppDiff.IsVisible || e.VerticalChange == 0 ||
                    Math.Abs(e.VerticalOffset - target.VerticalOffset) < 0.5) return;
                synchronizingCpp = true;
                try { target.ScrollToVerticalOffset(e.VerticalOffset); }
                finally { synchronizingCpp = false; }
            }));
        }

        void AttachAddressNavigation(CppCodeEditor editor, CppPane pane, bool before)
        {
            editor.PreviewMouseDoubleClick += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control ||
                    pane.AddressAt(editor.GetLineFromPoint(e.GetPosition(editor))) is not uint address) return;
                OpenWorkspaceCode(before, address, PatchCodeAction.Assembly);
                e.Handled = true;
            };
        }
    }

    private (LocalGameSource? Baseline, LocalGameSource? Side) ComparisonCardSources(bool before) =>
        (comparisonSources?.CardGame, before ? comparisonSources?.BeforeGame : comparisonSources?.AfterGame);

    private async void ComparisonModeChanged(object sender, RoutedEventArgs e) => await SwitchCodeViewAsync();

    private async Task SwitchCodeViewAsync(bool? before = null, uint? address = null)
    {
        var pair = SelectedDirectoryPair;
        bool assembly = assemblyMode = !assemblyMode;
        AssemblyMode.Content = assembly ? "C++" : "汇编";
        AssemblyMode.ToolTip = assembly ? "切换到 C++ 对照" : "切换到汇编对照";
        CppDiff.Visibility = assembly ? Visibility.Collapsed : Visibility.Visible;
        DiffGrid.Visibility = assembly ? Visibility.Visible : Visibility.Collapsed;
        await ShowSelectedPairAsync();
        if (before is not bool oldSide || assemblyMode != assembly || SelectedDirectoryPair != pair || !IsVisible) return;
        if (assembly)
        {
            if (address is uint rva && assemblyDisplayRows.FirstOrDefault(row => (oldSide ? row.Before : row.After)?.Rva == rva) is { } row)
            {
                DiffGrid.SelectedItem = row;
                DiffGrid.CurrentCell = new(row, DiffGrid.Columns[oldSide ? 0 : 1]);
                DiffGrid.ScrollIntoView(row);
            }
            DiffGrid.Focus();
        }
        else
        {
            (oldSide ? BeforeCpp : AfterCpp).Focus();
            if (address is uint rva) (oldSide ? beforePane : afterPane).RevealAddress(rva);
        }
    }

    private void ClearCppDiff()
    {
        if (beforePane == null || afterPane == null) return;
        beforePane.Clear();
        afterPane.Clear();
        overview.SetRows([]);
    }

    private async Task ShowCppDiffAsync(ClientFunctionIndex before, ClientFunctionIndex after,
        ClientFunctionPair pair, CancellationToken token)
    {
        var sources = comparisonSources;
        var leftAliases = SymbolAliases(true);
        var rightAliases = SymbolAliases(false);
        var result = await Task.Run(async () =>
        {
            var left = await ReadCppRevisionAsync(before, pair.BeforeRva, pair.Name, sources?.CardGame, sources?.BeforeGame, token);
            var right = await ReadCppRevisionAsync(after, pair.AfterRva, pair.Name, sources?.CardGame, sources?.AfterGame, token);
            left = ApplyCppEdits(left, before, pair.BeforeRva, leftAliases);
            right = ApplyCppEdits(right, after, pair.AfterRva, rightAliases);
            var rows = ClientCppDiff.Align(left.Lines.Select(line => line.Text).ToArray(), right.Lines.Select(line => line.Text).ToArray(), token);
            if (left.Status != null || right.Status != null)
                for (int i = 0; i < rows.Length; i++) rows[i] = rows[i] with { Changed = false };
            return (left, right, rows);
        }, token);
        token.ThrowIfCancellationRequested();
        synchronizingCpp = true;
        try
        {
            beforePane.LoadText(result.left, result.rows, before);
            afterPane.LoadText(result.right, result.rows, after);
            beforePane.SetDecorations(result.rows, afterPane);
            afterPane.SetDecorations(result.rows, beforePane);
            overview.SetRows(result.rows);
            BeforeCpp.ScrollToHome();
            AfterCpp.ScrollToHome();
        }
        finally { synchronizingCpp = false; }

        var failures = new List<string>(2);
        if (result.left.Status is { } leftIssue) failures.Add("旧版 · " + leftIssue);
        if (result.right.Status is { } rightIssue) failures.Add("新版 · " + rightIssue);
        ShowStatus(failures.Count == 0 ? null : string.Join("\n", failures));
    }

    private static async Task<CppRevision> ReadCppRevisionAsync(ClientFunctionIndex index, uint? rva, string name,
        LocalGameSource? baseline, LocalGameSource? game, CancellationToken token)
    {
        if (rva is not uint address) return new(name, [], false, "函数入口尚未定位。可用「指定 RVA」补全后重试。");
        var entry = index.Functions.FirstOrDefault(function => function.Rva == address);
        var labels = new Dictionary<(string Kind, uint Id), string>();
        var fields = new Dictionary<ExeFunctionResearchView.CppFieldLookup, ExeFunctionResearchView.CppFieldCard?>();
        if (entry?.CppPseudocode.Count > 0)
        {
            var references = entry.Annotations.ToLookup(reference => reference.Rva);
            var text = entry.CppPseudocode.Select(note => note.Text).ToArray();
            CppCodeEditor.FormatFunctionIndentation(text);
            var rowTypes = ExeFunctionResearchView.FindCppRowTypes(text);
            var lines = entry.CppPseudocode.Select((note, i) =>
            {
                var gameReferences = note.GameIdRvas.Append(note.Rva).SelectMany(anchor => references[anchor]).Distinct().ToArray();
                return WithDefaultComments(new CppRevisionLine(text[i], note.Rva == 0 ? null : note.Rva, gameReferences,
                    new(note.Text, note.Rva == 0 ? [] : [note.Rva]), i),
                    [note.Comment], ReadIdComments(text, i, true, gameReferences, rowTypes));
            }).ToArray();
            return new(name, lines, true, null);
        }
        try
        {
            var decompiled = await index.DecompileAsync(address, game, token);
            var lines = decompiled.SkipWhile(line => string.IsNullOrWhiteSpace(line.Text)).ToArray();
            string[] text = lines.Select(line => ExeFunctionResearchView.ApplyVerifiedCppLocals(line.Text, entry?.CppLocalNames)).ToArray();
            CppCodeEditor.FormatFunctionIndentation(text);
            var rowTypes = ExeFunctionResearchView.FindCppRowTypes(text);
            var notes = (entry?.Pseudocode ?? []).Where(note => note.Comment.Length > 0).ToLookup(note => note.Rva);
            var references = index.ReadInstructionReferences(index.DisassembleManual(address, token), token)
                .Concat(entry?.Annotations ?? []).Distinct().ToLookup(reference => reference.Rva);
            return new(name, lines.Select((line, i) =>
            {
                var comments = line.Rvas.SelectMany(anchor => notes[anchor]).Select(note => note.Comment).Distinct().ToArray();
                var gameReferences = line.Rvas.SelectMany(anchor => references[anchor]).Distinct().ToArray();
                return WithDefaultComments(new CppRevisionLine(text[i], line.Rvas.Count > 0 ? line.Rvas[0] : null,
                    gameReferences, line, decompiled.Count - lines.Length + i),
                    comments, ReadIdComments(text, i, false, gameReferences, rowTypes));
            }).ToArray(), false,
                lines.Length == 0 ? "Ghidra 没有生成伪代码。" : null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new(name, [], false, "反编译失败 · " + error.Message);
        }

        string[] ReadIdComments(string[] lines, int line, bool reviewed, IReadOnlyList<ClientFunctionAnnotation> references,
            IReadOnlyDictionary<string, string> rowTypes)
        {
            token.ThrowIfCancellationRequested();
            return ExeFunctionResearchView.ReadCppIdComments(lines[line], reviewed, name,
                ExeFunctionResearchView.PrecedingCppCode(line, row => lines[row]), baseline, game, labels, references, rowTypes, fields);
        }
    }

    private sealed class CppPane
    {
        private readonly CppCodeEditor editor;
        private readonly bool before;
        private CppRevision? revision;
        private CppPaneRow[] rows = [];
        private HashSet<string> returnedVariables = [];
        private IReadOnlyDictionary<string, string> rowTypes = new Dictionary<string, string>();
        private CppDiffGutter? gutter;

        internal CppPane(CppCodeEditor editor, bool before)
        {
            this.editor = editor;
            this.before = before;
        }

        internal void LoadText(CppRevision next, ClientCppDiff.Row[] alignment, ClientFunctionIndex index)
        {
            revision = next;
            returnedVariables = ExeFunctionResearchView.FindReturnedVariables(next.Lines.Select(line => line.Text));
            rowTypes = ExeFunctionResearchView.FindCppRowTypes(next.Lines.Select(line => line.Text));
            var comments = editor.SetCodeLines(alignment.Select(row => (before ? row.Before : row.After) is var line && line >= 0
                ? next.Lines[line].Text : "").ToArray(), index.ContainsImageAddress, CppCodeEditor.GeneratedIndentSize);
            editor.SetLineComments(comments);
            if (gutter != null) return;
            var view = editor.TextArea.TextView;
            gutter = new(editor, this);
            editor.TextArea.LeftMargins.Insert(0, gutter);
            view.BackgroundRenderers.Insert(0, new CppDiffBackground(this));
            view.VisualLinesChanged += (_, _) => gutter.InvalidateVisual();
            DataObject.AddCopyingHandler(editor.TextArea, CopyRealLines);
        }

        internal void SetDecorations(ClientCppDiff.Row[] alignment, CppPane counterpart)
        {
            rows = new CppPaneRow[alignment.Length];
            for (int i = 0; i < alignment.Length; i++)
            {
                var line = alignment[i];
                int original = before ? line.Before : line.After;
                ClientCppDiff.Span[] spans = [];
                if (line is { Changed: true, Before: >= 0, After: >= 0 })
                {
                    var changes = ClientCppDiff.ChangedSpans(editor.Document.GetText(editor.Document.GetLineByNumber(i + 1)),
                        counterpart.editor.Document.GetText(counterpart.editor.Document.GetLineByNumber(i + 1)));
                    spans = changes.Before;
                }
                rows[i] = new(original + 1, line.Changed, spans);
            }
            editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            gutter?.InvalidateVisual();
        }

        internal void Clear()
        {
            revision = null;
            rows = [];
            if (editor.Document.TextLength != 0) editor.SetCodeLines([]);
            gutter?.InvalidateVisual();
        }

        internal (string Kind, uint Id)? ReferenceAt(int row, int column)
        {
            if (revision == null || (uint)row >= (uint)rows.Length || rows[row].Number == 0 || editor.CodeLine(row) is not { } text)
                return null;
            int sourceRow = rows[row].Number - 1;
            var line = revision.Lines[sourceRow];
            if (editor.OriginalNumberLocation(row, column) is { } original) (text, column) = original;
            return ExeFunctionResearchView.FindComparisonGameReference(text, column, revision.Name, revision.Reviewed,
                line.References, returnedVariables,
                ExeFunctionResearchView.PrecedingCppCode(sourceRow, index => revision.Lines[index].Text));
        }

        internal ExeFunctionResearchView.CppFieldLookup? FieldAt(int row, int column)
        {
            if (revision == null || (uint)row >= (uint)rows.Length || rows[row].Number == 0 ||
                editor.CodeLine(row) is not { } text) return null;
            if (editor.OriginalNumberLocation(row, column) is { } original) (text, column) = original;
            return ExeFunctionResearchView.FindCppFieldLookup(text, column, rowTypes);
        }

        internal uint? AddressAt(int row) => revision != null && (uint)row < (uint)rows.Length && rows[row].Number > 0
            ? revision.Lines[rows[row].Number - 1].Address : null;

        internal void RevealAddress(uint address)
        {
            if (revision == null) return;
            int row = Array.FindIndex(rows, line => line.Number > 0 &&
                (revision.Lines[line.Number - 1].Address == address || revision.Lines[line.Number - 1].Source.Rvas.Contains(address)));
            if (row >= 0) editor.SetLinkedLine(row);
        }

        internal FunctionCommentAnchor? CommentAt(int row, uint function) =>
            revision != null && (uint)row < (uint)rows.Length && rows[row].Number > 0
                ? Anchor(revision, function, revision.Lines[rows[row].Number - 1]) : null;

        internal string? DefaultCommentAt(int row) => revision != null && (uint)row < (uint)rows.Length && rows[row].Number > 0
            ? revision.Lines[rows[row].Number - 1].DefaultComment : null;

        private void CopyRealLines(object sender, DataObjectCopyingEventArgs e)
        {
            if (editor.TextArea.Selection.SurroundingSegment is not { } selection || rows.Length == 0) return;
            var document = editor.Document;
            var first = document.GetLineByOffset(selection.Offset);
            var last = document.GetLineByOffset(selection.EndOffset);
            if (!rows.Skip(first.LineNumber - 1).Take(last.LineNumber - first.LineNumber + 1).Any(row => row.Number == 0)) return;
            var parts = new List<string>();
            for (var line = first; line != null && line.LineNumber <= last.LineNumber; line = line.NextLine)
            {
                if (rows[line.LineNumber - 1].Number == 0) continue;
                int start = Math.Min(Math.Max(line.Offset, selection.Offset), line.EndOffset);
                int end = Math.Min(line.EndOffset, selection.EndOffset);
                parts.Add(document.GetText(start, end - start));
            }
            var text = string.Join(Environment.NewLine, parts);
            e.DataObject.SetData(DataFormats.UnicodeText, text);
            e.DataObject.SetData(DataFormats.Text, text);
        }

        private sealed class CppDiffBackground(CppPane pane) : IBackgroundRenderer
        {
            public KnownLayer Layer => KnownLayer.Background;

            public void Draw(TextView view, DrawingContext dc)
            {
                if (!view.VisualLinesValid) return;
                foreach (var line in view.VisualLines)
                {
                    var documentLine = line.FirstDocumentLine;
                    var row = pane.RowAt(documentLine.LineNumber);
                    if (!row.Changed) continue;
                    double top = line.VisualTop - view.VerticalOffset;
                    dc.DrawRectangle(row.Number == 0 ? DiffHatching : pane.LineBrush, null,
                        new Rect(0, top, view.ActualWidth, line.Height));
                    foreach (var span in row.Spans)
                        foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(view,
                            new TextSegment { StartOffset = documentLine.Offset + span.Start, Length = span.Length }))
                            dc.DrawRectangle(pane.TextBrush, null, rect);
                }
            }
        }

        private CppPaneRow RowAt(int lineNumber) => lineNumber > 0 && lineNumber <= rows.Length ? rows[lineNumber - 1] : default;
        private Brush LineBrush => before ? DiffRemovedLine : DiffAddedLine;
        private Brush TextBrush => before ? DiffRemovedText : DiffAddedText;

        private sealed class CppDiffGutter(CppCodeEditor editor, CppPane pane) : FrameworkElement
        {
            protected override Size MeasureOverride(Size availableSize) => new(46, 0);

            protected override void OnRender(DrawingContext dc)
            {
                var view = editor.TextArea.TextView;
                if (!view.VisualLinesValid) return;
                var typeface = new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch);
                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                foreach (var visual in view.VisualLines)
                {
                    var row = pane.RowAt(visual.FirstDocumentLine.LineNumber);
                    double top = visual.VisualTop - view.VerticalOffset;
                    if (row.Changed && row.Number != 0)
                        dc.DrawRectangle(pane.LineBrush, null, new Rect(0, top, ActualWidth, visual.Height));
                    if (row.Number == 0) continue;
                    var number = Format(row.Number.ToString(CultureInfo.InvariantCulture), CodeEditorPalette.LineNumber);
                    dc.DrawText(number, new Point(Math.Max(0, ActualWidth - 16 - number.Width), top + (visual.Height - number.Height) / 2));
                    if (row.Changed)
                    {
                        var sign = Format(pane.before ? "−" : "+", pane.before ? DiffRemovedMark : DiffAddedMark);
                        dc.DrawText(sign, new Point(ActualWidth - 12, top + (visual.Height - sign.Height) / 2));
                    }
                }

                FormattedText Format(string text, Brush brush) => new(text, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, editor.FontSize - 1, brush, dpi);
            }
        }
    }

    private static readonly Brush DiffAddedLine = DiffBrush("#339BB955");
    private static readonly Brush DiffRemovedLine = DiffBrush("#33FF0000");
    private static readonly Brush DiffAddedText = DiffBrush("#26587C0C");
    private static readonly Brush DiffRemovedText = DiffBrush("#26AD0707");
    private static readonly Brush DiffAddedMark = DiffBrush("#587C0C");
    private static readonly Brush DiffRemovedMark = DiffBrush("#AD0707");
    private static readonly Brush DiffHatching = CreateDiffHatching();

    private static Brush DiffBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateDiffHatching()
    {
        var stroke = new Pen(DiffBrush("#33222222"), 1);
        var drawing = new GeometryDrawing(null, stroke, Geometry.Parse("M -1,1 L 1,-1 M -1,7 L 7,-1 M 5,7 L 7,5"));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 6, 6), Viewport = new Rect(0, 0, 6, 6)
        };
        brush.Freeze();
        return brush;
    }

    private sealed class CppOverview(CppCodeEditor editor) : FrameworkElement
    {
        private ClientCppDiff.Row[] rows = [];

        internal void SetRows(ClientCppDiff.Row[] value)
        {
            rows = value;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (rows.Length == 0 || ActualWidth <= 0) return;
            double step = ActualHeight / rows.Length;
            double half = ActualWidth / 2;
            for (int i = 0; i < rows.Length; i++)
            {
                if (!rows[i].Changed) continue;
                if (rows[i].Before >= 0) dc.DrawRectangle(DiffRemovedMark, null, new Rect(0, i * step, half, Math.Max(2, step)));
                if (rows[i].After >= 0) dc.DrawRectangle(DiffAddedMark, null, new Rect(half, i * step, half, Math.Max(2, step)));
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (rows.Length == 0 || ActualHeight <= 0) return;
            int line = Math.Clamp((int)(e.GetPosition(this).Y / ActualHeight * rows.Length) + 1, 1, rows.Length);
            editor.ScrollToLine(line);
            e.Handled = true;
        }
    }
}
