using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record ComparisonRow(string Change, ClientFunctionInstruction? Other, ClientFunctionInstruction? Current,
        ClientFunctionIndex OtherIndex, ClientFunctionIndex CurrentIndex)
    {
        public string OtherAddress => Other is { } ins ? Hex(ins.Rva) : "";
        public string CurrentAddress => Current is { } ins ? Hex(ins.Rva) : "";
        public string OtherText => Format(OtherIndex, Other);
        public string CurrentText => Format(CurrentIndex, Current);

        private static string Format(ClientFunctionIndex index, ClientFunctionInstruction? instruction) => instruction is { } ins
            ? string.Concat(index.FormatInstruction(ins).Select(token => token.Text)) + "  [" +
              string.Concat(index.FormatMachineBytes(ins).Select(token => token.Text)) + "]" : "";
    }

    private sealed record ComparisonResult(ComparisonRow[] Rows, bool MatchedByInstruction);

    private readonly Dictionary<uint, uint> comparisonAddresses = [];
    private CancellationTokenSource? comparisonFileRequest;
    private CancellationTokenSource? comparisonReadRequest;
    private ClientFunctionIndex? comparisonIndex;
    private bool comparisonPrepared;

    private void ChooseComparison(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择对照构建的客户端 EXE",
            Filter = "客户端 EXE (*.exe)|*.exe",
            CheckFileExists = true
        };
        var accepted = Window.GetWindow(this) is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (accepted != true) return;
        ResetComparison();
        ClearComparisonButton.IsEnabled = true;
        CompareSummary.Text = "正在读取对照 EXE 和构建指纹…";
        comparisonFileRequest = new CancellationTokenSource();
        Track(ReadComparisonFileAsync(dialog.FileName, comparisonFileRequest));
    }

    private void ClearComparison(object sender, RoutedEventArgs e) => ResetComparison();

    private void CancelComparisonReads()
    {
        comparisonFileRequest?.Cancel();
        comparisonReadRequest?.Cancel();
    }

    private void ResetComparison()
    {
        comparisonFileRequest?.Cancel();
        comparisonFileRequest = null;
        comparisonIndex = null;
        comparisonAddresses.Clear();
        ClearComparisonButton.IsEnabled = false;
        ResetComparisonResult();
    }

    private void ResetComparisonResult()
    {
        comparisonReadRequest?.Cancel();
        comparisonReadRequest = null;
        comparisonPrepared = false;
        CompareRows.ItemsSource = null;
        CompareSummary.Text = comparisonFileRequest != null ? "正在读取对照 EXE 和构建指纹…" :
            comparisonIndex is { } other ? $"对照 EXE · {BuildText(other)}" : "打开另一个构建的 EXE 以对照此函数。";
        CompareSummary.ToolTip = null;
        ComparisonRva.IsEnabled = ApplyComparisonButton.IsEnabled = comparisonIndex != null;
        ComparisonRva.Clear();
    }

    private async Task ReadComparisonFileAsync(string path, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var result = await Task.Run(() => ClientFunctionIndex.Open(path, token), token);
            token.ThrowIfCancellationRequested();
            comparisonIndex = result;
            ComparisonRva.IsEnabled = ApplyComparisonButton.IsEnabled = true;
            CompareSummary.Text = $"对照 EXE · {BuildText(result)}";
            if (currentPage == "compare") EnsureComparison();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) CompareSummary.Text = "无法读取对照 EXE · " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(comparisonFileRequest, request)) comparisonFileRequest = null;
            request.Dispose();
        }
    }

    private void ComparisonRvaKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ApplyComparison(sender, e);
    }

    private void ApplyComparison(object sender, RoutedEventArgs e)
    {
        if (analysis is not { } current || comparisonIndex == null) return;
        string address = ComparisonRva.Text.Trim();
        if (address.Length == 0) comparisonAddresses.Remove(current.Entry.Rva);
        else if (TryParseRva(address, out uint rva)) comparisonAddresses[current.Entry.Rva] = rva;
        else
        {
            CompareSummary.Text = "请输入有效的十六进制对照 RVA，例如 0x123400。";
            return;
        }
        ResetComparisonResult();
        EnsureComparison();
    }

    private void EnsureComparison()
    {
        if (stopped || comparisonPrepared || comparisonIndex is not { } other || index is not { } currentIndex || analysis is not { } current)
            return;
        comparisonPrepared = true;
        CompareSummary.ToolTip = $"对照 SHA-256  {other.Sha256}\n当前 SHA-256  {currentIndex.Sha256}";
        uint? manualRva = comparisonAddresses.TryGetValue(current.Entry.Rva, out uint address) ? address : null;
        ComparisonRva.Text = manualRva is { } rva ? Hex(rva) : "";
        var known = currentIndex.Functions.Contains(current.Entry) ? other.Functions.FirstOrDefault(item =>
            string.Equals(item.Name, current.Entry.Name, StringComparison.Ordinal)) : null;
        if (manualRva == null && known == null)
        {
            CompareSummary.Text = $"对照 EXE · {BuildText(other)}\n此对照缺少同名已核条目。可手工指定对照 EXE 的十六进制 RVA。";
            return;
        }

        CompareSummary.Text = $"正在分析对照 EXE · {BuildText(other)}…";
        comparisonReadRequest = new CancellationTokenSource();
        Track(ReadComparisonAsync(currentIndex, current, other, known, manualRva, comparisonReadRequest));
    }

    private async Task ReadComparisonAsync(ClientFunctionIndex currentIndex, ClientFunctionAnalysis current, ClientFunctionIndex other,
        ClientFunctionEntry? known, uint? manualRva, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var (reference, diff) = await Task.Run(() =>
            {
                var reference = manualRva is { } address ? other.DisassembleManual(address, token) : other.Disassemble(known!, token);
                return (reference, CompareInstructions(other, reference, currentIndex, current, token));
            }, token);
            token.ThrowIfCancellationRequested();
            CompareRows.ItemsSource = diff.Rows;
            int differences = diff.Rows.Count(row => row.Change.Length > 0);
            var pair = manualRva is { } rva ? $"手工指定 {Hex(rva)}，配对关系待核对"
                : $"两个指纹目录均收录 {current.Entry.Name}";
            var identity = string.Equals(other.Sha256, currentIndex.Sha256, StringComparison.OrdinalIgnoreCase) ? " · EXE 指纹相同" : "";
            CompareSummary.Text = $"对照 {other.Build} · RVA {Hex(reference.Entry.Rva)}  /  当前 {currentIndex.Build} · RVA {Hex(current.Entry.Rva)}{identity}\n" +
                $"{pair} · {differences:N0} 行有差异" +
                (diff.MatchedByInstruction ? "" : " · 规模超过自动对齐上限，按指令序号显示");
            CompareSummary.ToolTip = $"对照定位依据  {reference.Entry.Evidence}\n对照 SHA-256  {other.Sha256}\n当前 SHA-256  {currentIndex.Sha256}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) CompareSummary.Text = "无法对照函数 · " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(comparisonReadRequest, request)) comparisonReadRequest = null;
            request.Dispose();
        }
    }

    private static ComparisonResult CompareInstructions(ClientFunctionIndex oldIndex, ClientFunctionAnalysis oldFunction,
        ClientFunctionIndex currentIndex, ClientFunctionAnalysis currentFunction, CancellationToken token)
    {
        var oldRows = oldFunction.Instructions;
        var currentRows = currentFunction.Instructions;
        if ((long)(oldRows.Count + 1) * (currentRows.Count + 1) > 2_000_000)
        {
            var ordered = new ComparisonRow[Math.Max(oldRows.Count, currentRows.Count)];
            for (int i = 0; i < ordered.Length; i++)
            {
                if ((i & 0xFF) == 0) token.ThrowIfCancellationRequested();
                var old = i < oldRows.Count ? oldRows[i] : null;
                var current = i < currentRows.Count ? currentRows[i] : null;
                ordered[i] = DescribeDifference(old, current, sameInstruction: old?.Text == current?.Text, oldIndex, currentIndex);
            }
            return new(ordered, false);
        }

        var oldSymbols = oldIndex.Functions.ToDictionary(entry => entry.Rva, entry => entry.Name);
        var currentSymbols = currentIndex.Functions.ToDictionary(entry => entry.Rva, entry => entry.Name);
        var oldKeys = oldRows.Select(row => ComparisonKey(row, oldFunction.Entry, oldSymbols)).ToArray();
        var currentKeys = currentRows.Select(row => ComparisonKey(row, currentFunction.Entry, currentSymbols)).ToArray();
        var matches = new int[oldKeys.Length + 1, currentKeys.Length + 1];
        for (int i = oldKeys.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            for (int j = currentKeys.Length - 1; j >= 0; j--)
                matches[i, j] = oldKeys[i] == currentKeys[j] ? 1 + matches[i + 1, j + 1] : Math.Max(matches[i + 1, j], matches[i, j + 1]);
        }

        var result = new List<ComparisonRow>();
        int previousOld = 0, previousCurrent = 0, nextOld = 0, nextCurrent = 0;
        while (nextOld < oldKeys.Length && nextCurrent < currentKeys.Length)
        {
            token.ThrowIfCancellationRequested();
            if (oldKeys[nextOld] == currentKeys[nextCurrent])
            {
                AddChangedRows(nextOld, nextCurrent);
                result.Add(DescribeDifference(oldRows[nextOld++], currentRows[nextCurrent++], sameInstruction: true, oldIndex, currentIndex));
                previousOld = nextOld;
                previousCurrent = nextCurrent;
            }
            else if (matches[nextOld + 1, nextCurrent] >= matches[nextOld, nextCurrent + 1])
                nextOld++;
            else
                nextCurrent++;
        }
        AddChangedRows(oldKeys.Length, currentKeys.Length);
        return new(result.ToArray(), true);

        void AddChangedRows(int oldEnd, int currentEnd)
        {
            while (previousOld < oldEnd || previousCurrent < currentEnd)
            {
                if ((result.Count & 0xFF) == 0) token.ThrowIfCancellationRequested();
                var old = previousOld < oldEnd ? oldRows[previousOld++] : null;
                var current = previousCurrent < currentEnd ? currentRows[previousCurrent++] : null;
                result.Add(DescribeDifference(old, current, sameInstruction: false, oldIndex, currentIndex));
            }
        }
    }

    private static string ComparisonKey(ClientFunctionInstruction instruction, ClientFunctionEntry entry, IReadOnlyDictionary<uint, string> knownTargets)
    {
        if (instruction.TargetRva is not { } address) return instruction.Text;
        var output = instruction.Text;
        var addressText = Hex(address);
        if (!output.EndsWith(addressText, StringComparison.OrdinalIgnoreCase)) return output;
        if (entry.Rva <= address && address < entry.EndRva) return output[..^addressText.Length] + "+" + Hex(address - entry.Rva);
        return knownTargets.TryGetValue(address, out var name) ? output[..^addressText.Length] + name : output;
    }

    private static ComparisonRow DescribeDifference(ClientFunctionInstruction? old, ClientFunctionInstruction? current,
        bool sameInstruction, ClientFunctionIndex oldIndex, ClientFunctionIndex currentIndex)
    {
        string label = old == null ? "新增" : current == null ? "缺少" : !sameInstruction ? "指令" :
            old.Bytes != current.Bytes ? "机器码" : old.Text != current.Text ? "目标地址" : old.Rva != current.Rva ? "RVA" : "";
        return new(label, old, current, oldIndex, currentIndex);
    }
}
