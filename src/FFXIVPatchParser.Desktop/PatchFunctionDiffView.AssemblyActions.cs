using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class PatchFunctionDiffView
{
    private sealed record AssemblyDiffRow(ClientFunctionDiffLine Source, ClientInstructionToken[] BeforeSegments,
        ClientInstructionToken[] AfterSegments, string? BeforeComment, string? AfterComment)
    {
        public string Change => Source.Change;
        public ClientFunctionInstruction? Before => Source.Before;
        public ClientFunctionInstruction? After => Source.After;
        public AssemblyRowReference[]? BeforeReference { get; init; }
        public AssemblyRowReference[]? AfterReference { get; init; }
    }

    private readonly ObservableCollection<AssemblyDiffRow> assemblyDisplayRows = [];
    private IReadOnlyList<ClientFunctionDiffLine> assemblySourceRows = [];
    private Dictionary<uint, AssemblyRowReference[]> beforeAssemblyReferences = [], afterAssemblyReferences = [];
    private readonly Dictionary<(string Build, uint Rva), Dictionary<int, CodeNumberRadix>> diffAssemblyRadices = [];

    private void InitializeAssemblyActions()
    {
        DiffGrid.PreviewKeyDown += AssemblyActionKeyDown;
        DiffGrid.PreviewMouseRightButtonDown += AssemblyActionMenu;
        InputMethod.SetIsInputMethodEnabled(DiffGrid, false);
    }

    private static Dictionary<uint, AssemblyRowReference[]> AssemblyReferences(ClientFunctionIndex index,
        ClientFunctionAnalysis? function, LocalGameSource? baseline, LocalGameSource? side, CancellationToken token) =>
        function == null ? [] : ReadAssemblyReferences(index.ReadInstructionReferences(function, token), baseline, side, token);

    internal static Dictionary<uint, AssemblyRowReference[]> ReadAssemblyReferences(IEnumerable<ClientFunctionAnnotation> references,
        LocalGameSource? baseline, LocalGameSource? side, CancellationToken token)
    {
        var result = new Dictionary<uint, AssemblyRowReference[]>();
        var labels = new Dictionary<(string Kind, uint Id), string?>();
        var groups = references.Where(reference => ComparisonActionCards.HasIdAnnotation(reference.Kind)).GroupBy(reference => reference.Rva);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            var row = new List<AssemblyRowReference>();
            foreach (var (kind, id, operand) in group.Select(reference => (reference.Kind, reference.Id, reference.OperandIndex)).Distinct())
            {
                var key = (kind, id);
                if (!labels.TryGetValue(key, out var label))
                    labels[key] = label = ComparisonActionCards.ReadLabel(baseline, side, kind, id);
                row.Add(new(kind, id, label, operand));
            }
            result[group.Key] = row.ToArray();
        }
        return result;
    }

    internal static string? AssemblyDefaultComment(string? existing, AssemblyRowReference[]? references)
    {
        if (references == null) return existing;
        foreach (var reference in references)
        {
            string annotation = ComparisonActionCards.FormatIdAnnotation(reference.Kind, reference.Id, reference.Label);
            if (string.IsNullOrWhiteSpace(existing)) existing = annotation;
            else if (!existing.Contains(annotation, StringComparison.Ordinal)) existing += $" · {annotation}";
        }
        return existing;
    }

    private string? DiffAssemblyDefaultComment(bool before, uint rva) => AssemblyDefaultComment(
        (before ? beforeIndex : afterIndex)?.GetDefaultAssemblyComment(rva),
        (before ? beforeAssemblyReferences : afterAssemblyReferences).GetValueOrDefault(rva));

    private void BindAssemblyRows(IReadOnlyList<ClientFunctionDiffLine> rows)
    {
        assemblySourceRows = rows;
        DiffGrid.ItemsSource = null;
        assemblyDisplayRows.Clear();
        foreach (var row in rows) assemblyDisplayRows.Add(RenderAssemblyRow(row));
        DiffGrid.ItemsSource = assemblyDisplayRows;
    }

    private AssemblyDiffRow RenderAssemblyRow(ClientFunctionDiffLine source)
    {
        ClientInstructionToken[] Segments(bool before, ClientFunctionInstruction? instruction)
        {
            var index = before ? beforeIndex : afterIndex;
            if (index == null || instruction == null) return [];
            var aliases = SymbolAliases(before);
            var tokens = index.FormatInstruction(instruction, resolveName: rva => aliases.GetValueOrDefault(rva),
                operandColumn: ClientFunctionIndex.DefaultInstructionOperandColumn, showMemoryInitialValue: true);
            if (diffAssemblyRadices.TryGetValue((index.Sha256, instruction.Rva), out var radices))
                ExeFunctionResearchView.FormatAssemblyNumbers(tokens, radices);
            return tokens;
        }

        string? Comment(bool before, ClientFunctionInstruction? instruction) => instruction is null ? null
            : SharedNotes(before)?.Get(FunctionCommentAnchor.Assembly(instruction.Rva)) ??
                DiffAssemblyDefaultComment(before, instruction.Rva);
        return new(source, Segments(true, source.Before), Segments(false, source.After),
            Comment(true, source.Before), Comment(false, source.After))
        {
            BeforeReference = source.Before is { } left ? beforeAssemblyReferences.GetValueOrDefault(left.Rva) : null,
            AfterReference = source.After is { } right ? afterAssemblyReferences.GetValueOrDefault(right.Rva) : null
        };
    }

    private void RefreshAssemblyActionLine(int line)
    {
        assemblyDisplayRows[line] = RenderAssemblyRow(assemblySourceRows[line]);
        DiffGrid.SelectedIndex = line;
    }

    private uint? DiffOperandTarget(bool before, ClientFunctionInstruction instruction) =>
        instruction.TargetRva ?? (before ? beforeIndex : afterIndex)?.FormatInstruction(instruction)
            .FirstOrDefault(t => t.AddressRva.HasValue).AddressRva;

    private void EditDiffAssemblyNote(bool before, int line, uint rva)
    {
        if (SharedNotes(before) is { } notes && ExeFunctionResearchView.EditFunctionComment(this, notes,
            FunctionCommentAnchor.Assembly(rva), $"汇编 · RVA 0x{rva:X}",
            defaultText: DiffAssemblyDefaultComment(before, rva)))
            RefreshAssemblyActionLine(line);
    }

    private async void AssemblyActionKeyDown(object sender, KeyEventArgs e)
    {
        if (DiffGrid.CurrentItem is not AssemblyDiffRow row) return;
        bool before = DiffGrid.CurrentColumn == DiffGrid.Columns[0];
        if ((before ? row.Before : row.After) is not { } instruction) return;
        int line = DiffGrid.Items.IndexOf(row);
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        uint rva = instruction.Rva;
        uint target = DiffOperandTarget(before, instruction) ?? rva;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.T or Key.I or Key.B)
            OpenWorkspaceCode(before, rva, key switch { Key.T => PatchCodeAction.SearchText, Key.I => PatchCodeAction.SearchValue, _ => PatchCodeAction.SearchSignature });
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else switch (key)
        {
            case Key.Tab:
                e.Handled = true;
                await SwitchCodeViewAsync(before, rva);
                break;
            case Key.X: OpenWorkspaceCode(before, target, PatchCodeAction.References); break;
            case Key.F12:
                OpenWorkspaceCode(before, target, instruction.Flow == "Call" ? PatchCodeAction.Assembly : PatchCodeAction.References);
                break;
            case Key.N: RequestSymbolRename(before, target); break;
            case Key.OemQuestion: case Key.Divide: EditDiffAssemblyNote(before, line, rva); break;
            case Key.G: OpenWorkspaceCode(before, rva, PatchCodeAction.GoToAddress); break;
            default: return;
        }
        e.Handled = true;
    }

    private void AssemblyActionMenu(object sender, MouseButtonEventArgs e)
    {
        if (AssemblyCell(e.OriginalSource) is not { } cell || cell.DataContext is not AssemblyDiffRow row) return;
        bool before = cell.Column == DiffGrid.Columns[0];
        var index = before ? beforeIndex : afterIndex;
        if ((before ? row.Before : row.After) is not { } instruction || index == null) return;
        cell.Focus();
        DiffGrid.CurrentCell = new(row, cell.Column);
        int line = DiffGrid.Items.IndexOf(row);
        DiffGrid.SelectedIndex = line;
        uint rva = instruction.Rva;
        var displayed = before ? row.BeforeSegments : row.AfterSegments;
        int hitIndex = AssemblySegmentIndex(e.OriginalSource);
        uint? operand = (uint)hitIndex < (uint)displayed.Length ? displayed[hitIndex].AddressRva : null;
        operand ??= DiffOperandTarget(before, instruction);
        uint target = operand ?? rva;
        var menu = new ContextMenu { PlacementTarget = cell };
        void Item(string label, Action run, string gesture = "")
        {
            var item = new MenuItem { Header = label, InputGestureText = gesture };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        Item("在 SqPack 代码中打开此行", () => OpenWorkspaceCode(before, rva, PatchCodeAction.Assembly));
        if (operand is uint destination)
            Item($"转到目标 0x{index.ImageBase + destination:X}", () => OpenWorkspaceCode(before, destination, PatchCodeAction.Assembly), "F12");
        Item("查看引用", () => OpenWorkspaceCode(before, target, PatchCodeAction.References), "X");
        Item("重命名符号…", () => RequestSymbolRename(before, target), "N");
        Item("编辑本行注释…", () => EditDiffAssemblyNote(before, line, rva), "/");
        Item("调用关系", () => OpenWorkspaceCode(before, rva, PatchCodeAction.Calls));
        Item("定位证据", () => OpenWorkspaceCode(before, rva, PatchCodeAction.Evidence));
        Item("分支图", () => OpenWorkspaceCode(before, rva, PatchCodeAction.Branches));
        menu.Items.Add(new Separator());
        Item("转到地址…", () => OpenWorkspaceCode(before, rva, PatchCodeAction.GoToAddress), "G");
        Item("查找签名…", () => OpenWorkspaceCode(before, rva, PatchCodeAction.SearchSignature), "Alt+B");
        Item("查找文本…", () => OpenWorkspaceCode(before, rva, PatchCodeAction.SearchText), "Alt+T");
        Item("查找数值…", () => OpenWorkspaceCode(before, rva, PatchCodeAction.SearchValue), "Alt+I");
        var aliases = SymbolAliases(before);
        var tokens = index.FormatInstruction(instruction, resolveName: address => aliases.GetValueOrDefault(address),
            operandColumn: ClientFunctionIndex.DefaultInstructionOperandColumn, showMemoryInitialValue: true);
        var references = before ? row.BeforeReference : row.AfterReference;
        Point? cardOrigin = PresentationSource.FromVisual(cell) == null ? null : cell.PointToScreen(Mouse.GetPosition(cell));
        int numberSlot = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (!ExeFunctionResearchView.IsAssemblyNumberSlot(token)) continue;
            int slot = numberSlot++;
            if (hitIndex >= 0 && hitIndex != i || !ExeFunctionResearchView.TryAssemblyValue(token, out ulong bits)) continue;
            var number = new MenuItem { Header = $"数值 {token.Text}" };
            var choices = CodeNumberRadixMenu.CreateItems(token.NumberByteCount, radix => ExeFunctionResearchView.AssemblyValueText(token, bits, radix), radix =>
            {
                if (!diffAssemblyRadices.TryGetValue((index.Sha256, rva), out var radices))
                    diffAssemblyRadices[(index.Sha256, rva)] = radices = [];
                radices[slot] = radix;
                RefreshAssemblyActionLine(line);
            });
            if (ExeFunctionResearchView.CanUseAssemblyNumberAsId(token))
                choices = ComparisonActionCards.AddIdMenu(choices, bits, cell, () => ComparisonCardSources(before));
            foreach (var item in choices)
                number.Items.Add(item);
            if (references != null)
                foreach (var reference in references.Where(reference =>
                    AssemblySyntaxText.MatchesGameReference(tokens, i, reference.OperandIndex, reference.Id))
                    .DistinctBy(reference => (reference.Kind, reference.Id)))
                {
                    var verified = new MenuItem { Header = $"查看 {reference.Kind} #{reference.Id}" };
                    verified.Click += async (_, _) => await ComparisonActionCards.ShowIdCardAsync(cell, cardOrigin,
                        () => ComparisonCardSources(before), reference.Kind, reference.Id);
                    number.Items.Add(verified);
                }
            menu.Items.Add(number);
        }
        menu.Items.Add(new Separator());
        Item("复制指令", () => CopyAssemblyText(string.Concat(displayed.Select(token => token.Text))));
        Item("复制机器码", () => CopyAssemblyText(instruction.Bytes));
        Item("复制 VA", () => CopyAssemblyText($"0x{index.ImageBase + rva:X}"));
        Item("复制 RVA", () => CopyAssemblyText($"0x{rva:X}"));
        if (instruction.FileOffset >= 0) Item("复制文件偏移", () => CopyAssemblyText($"0x{instruction.FileOffset:X}"));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static DataGridCell? AssemblyCell(object source)
    {
        var element = (source as Run)?.Parent as Visual ?? source as Visual;
        while (element != null && element is not DataGridCell) element = VisualTreeHelper.GetParent(element) as Visual;
        return element as DataGridCell;
    }

    private static int AssemblySegmentIndex(object source) => source is Run { Parent: AssemblySyntaxText syntax } run
        ? syntax.Inlines.ToList().IndexOf(run) : -1;

    private async void CopyAssemblyText(string text)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        try
        {
            if (!await ClipboardText.TryCopyAsync(new WindowInteropHelper(owner).Handle, text)) ShowStatus("剪贴板正忙，请重试。");
        }
        catch (System.ComponentModel.Win32Exception error) { ShowStatus(error.Message); }
    }
}
