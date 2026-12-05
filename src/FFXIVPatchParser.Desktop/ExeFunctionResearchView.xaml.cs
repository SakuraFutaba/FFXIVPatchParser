using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public sealed class ExeFunctionNavigateEventArgs(uint rva, long fileOffset) : EventArgs
{
    public uint Rva { get; } = rva;
    public long FileOffset { get; } = fileOffset;
}

public sealed class ExeGameDataNavigateEventArgs(string sheet, uint rowId) : EventArgs
{
    public string Sheet { get; } = sheet;
    public uint RowId { get; } = rowId;
}

public partial class ExeFunctionResearchView : UserControl
{
    public static readonly DependencyProperty AssemblyNumberFormatIndexProperty = DependencyProperty.Register(
        nameof(AssemblyNumberFormatIndex), typeof(int), typeof(ExeFunctionResearchView), new PropertyMetadata(1));

    public int AssemblyNumberFormatIndex
    {
        get => (int)GetValue(AssemblyNumberFormatIndexProperty);
        set => SetValue(AssemblyNumberFormatIndexProperty, value);
    }

    private sealed record FunctionChoice(ClientFunctionDirectoryEntry Directory, ClientFunctionEntry? Entry = null, string? Alias = null)
    {
        public string Name => Alias ?? Directory.Name;
        public uint Rva => Directory.Rva;
        public string Address => Hex(Rva);
        public string DirectoryLabel
        {
            get
            {
                int parameterList = Name.IndexOf('(');
                int lastNameCharacter = parameterList < 0 ? Name.Length - 1 : parameterList - 1;
                if (lastNameCharacter < 0) return Name;
                int member = Name.LastIndexOf('.', lastNameCharacter);
                int owner = member > 0 ? Name.LastIndexOf('.', member - 1) : -1;
                return owner < 0 ? Name : Name[(owner + 1)..];
            }
        }
        public string DirectoryToolTip => $"{Name} · {Address}";
    }

    private sealed class AssemblyRow(ClientFunctionInstruction instruction, ClientFunctionIndex? index = null,
        Func<uint, string?>? resolveName = null) : INotifyPropertyChanged
    {
        private string? comment;
        public ClientFunctionInstruction Instruction { get; } = instruction;
        public ClientFunctionIndex? Index { get; } = index;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string? Comment
        {
            get => comment;
            set
            {
                if (comment == value) return;
                comment = value;
                PropertyChanged?.Invoke(this, new(nameof(Comment)));
            }
        }

        public string Address => Hex(Instruction.Rva);
        public string MachineCode => FormatMachineCode(Instruction.Bytes);
        public IReadOnlyList<ClientInstructionToken>? HexInstruction => Index?.FormatInstruction(Instruction, true, resolveName);
        public IReadOnlyList<ClientInstructionToken>? DecimalInstruction => Index?.FormatInstruction(Instruction, false, resolveName);
        public IReadOnlyList<ClientInstructionToken>? MachineTokens => Index?.FormatMachineBytes(Instruction);

        public void RefreshSymbols()
        {
            PropertyChanged?.Invoke(this, new(nameof(HexInstruction)));
            PropertyChanged?.Invoke(this, new(nameof(DecimalInstruction)));
        }

        public string FlowText => Instruction.Flow switch
        {
            "Next" => "",
            "ConditionalBranch" => "条件跳转 " + Target(Instruction.TargetRva),
            "UnconditionalBranch" => "跳转 " + Target(Instruction.TargetRva),
            "IndirectBranch" => "间接跳转，目标未解析",
            "Call" => "调用 " + Target(Instruction.TargetRva),
            "IndirectCall" => "间接调用，目标未解析",
            "Return" => "返回",
            "Exception" => "异常或无效指令",
            "Interrupt" => "中断",
            _ => Instruction.Flow
        };

        private static string Target(uint? rva) => rva is { } address ? Hex(address) : "目标未解析";

        private static string FormatMachineCode(string bytes)
        {
            if (bytes.Length <= 2) return bytes;

            return string.Create(bytes.Length + bytes.Length / 2 - 1, bytes, static (text, hex) =>
            {
                int position = 0;
                for (int i = 0; i < hex.Length; i += 2)
                {
                    if (i != 0) text[position++] = ' ';
                    text[position++] = hex[i];
                    text[position++] = hex[i + 1];
                }
            });
        }
    }

    private sealed record CallRow(string Direction, uint Site, uint? Target, string OtherName)
    {
        public string SiteAddress => Hex(Site);
        public string TargetAddress => Target is { } rva ? Hex(rva) : "未解析";
    }

    private readonly HashSet<Task> reads = [];
    private readonly Stack<uint> jumpHistory = [];
    private readonly Dictionary<string, FrameworkElement> pages;
    private LocalGameSource? source;
    private ClientFunctionIndex? index;
    private ClientFunctionAnalysis? analysis;
    private FunctionChoice[] functions = [];
    private FunctionChoice? selection;
    private FunctionChoice? manualChoice;
    private CancellationTokenSource? indexRequest;
    private CancellationTokenSource? analysisRequest;
    private CancellationTokenSource? functionFilterRequest;
    private uint? deferredAddress;
    private string currentPage = "assembly";
    private bool changingList;
    private bool stopped;

    public event EventHandler<ExeFunctionNavigateEventArgs>? NavigateRequested;
    public event EventHandler<ExeGameDataNavigateEventArgs>? GameDataNavigateRequested;
    internal event Action? FunctionChosen;
    internal FrameworkElement FunctionDirectory => FunctionDirectoryPane;
    internal TextBox DirectoryFilter => FunctionSearch;

    public ExeFunctionResearchView()
    {
        InitializeComponent();
        AssemblyBranches.Attach(AssemblyRows);
        InitializeSignaturePanel();
        FunctionLayout.Children.Remove(FunctionDirectoryPane);
        pages = new()
        {
            ["assembly"] = AssemblyPage, ["calls"] = CallsPage, ["evidence"] = EvidencePage,
            ["flow"] = FlowPage,
            ["compare"] = ComparePage, ["cpp"] = CppPage, ["signatures"] = SignaturePanel
        };
        ClearFunction();
        ReadStatus.Text = "连接游戏目录后可读取客户端函数。";
    }

    public void SetSource(LocalGameSource? next)
    {
        if (ReferenceEquals(source, next)) return;
        indexRequest?.Cancel();
        indexRequest = null;
        functionFilterRequest?.Cancel();
        functionFilterRequest = null;
        ResetComparison();
        SignaturePanel.SetIndex(null);
        cachedCallers.Clear();
        cachedCallerEntries.Clear();
        source = next;
        index = null;
        localNames = [];
        localAddresses.Clear();
        originalCppNames.Clear();
        stopped = false;
        deferredAddress = null;
        jumpHistory.Clear();
        BackButton.IsEnabled = false;
        functions = [];
        manualChoice = null;
        selection = null;
        SetFunctionList([]);
        ClearFunction();
        SelectPage(AssemblyTab);
        FunctionSearch.Clear();
        FunctionSearch.IsEnabled = false;
        NavigationStatus.Text = "";
        ReadStatus.Text = source == null ? "连接游戏目录后可读取客户端函数。" : "";
        EnsureIndex();
    }

    public void Clear() => SetSource(null);

    public Task StopAsync()
    {
        stopped = true;
        indexRequest?.Cancel();
        analysisRequest?.Cancel();
        functionFilterRequest?.Cancel();
        cppRequest?.Cancel();
        ResetInstructionTooltips();
        StopFunctionDetails();
        CancelComparisonReads();
        return Task.WhenAll(reads.ToArray());
    }

    public void OpenAtRva(uint rva)
    {
        if (index == null)
        {
            deferredAddress = rva;
            EnsureIndex();
            return;
        }
        FollowAddress(rva);
    }

    private void ViewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) EnsureIndex();
    }

    private void EnsureIndex()
    {
        if (stopped || (!IsVisible && !FunctionDirectoryPane.IsVisible) || source is not { } game ||
            index != null || indexRequest != null) return;
        ReadStatus.Text = "正在读取客户端 EXE 和构建指纹…";
        indexRequest = new CancellationTokenSource();
        Track(ReadIndexAsync(game, indexRequest));
    }

    private async Task ReadIndexAsync(LocalGameSource game, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var (result, entries) = await Task.Run(() =>
            {
                var loadedIndex = game.ReadClientFunctionIndex(token);
                var named = loadedIndex.Functions.ToDictionary(entry => entry.Rva);
                var choices = loadedIndex.DirectoryFunctions.Select(entry => new FunctionChoice(entry, named.GetValueOrDefault(entry.Rva))).ToArray();
                return (loadedIndex, choices);
            }, token);
            token.ThrowIfCancellationRequested();
            index = result;
            LoadLocalSymbolNames();
            FunctionSearch.IsEnabled = true;
            functions = localNames.Count == 0 ? entries : entries.Select(entry => localNames.TryGetValue(entry.Rva, out string? name)
                ? entry with { Alias = name } : entry).ToArray();
            UpdateSignaturePage();
            ReadStatus.Text = functions.Length == 0
                ? "客户端没有可列出的函数。可输入十六进制 RVA 查看本地汇编。"
                : "选择函数查看汇编和定位证据。";
            UpdateFunctionList();
            if (deferredAddress is { } address)
            {
                deferredAddress = null;
                FollowAddress(address, remember: false);
            }
            else if (functions.Length > 0 && IsVisible)
            {
                var first = result.Functions.FirstOrDefault() is { } known ? FindDirectoryEntry(known.Rva) : null;
                first ??= functions[0];
                StartAnalysis(first, first.Rva, manual: first.Entry == null);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ReadStatus.Text = "无法读取客户端 EXE · " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(indexRequest, request)) indexRequest = null;
            request.Dispose();
        }
    }

    private async void Track(Task task)
    {
        reads.Add(task);
        try { await task; }
        finally { reads.Remove(task); }
    }

    private static string BuildText(ClientFunctionIndex value) =>
        $"{value.Build} · {(value.CatalogMatched ? "已匹配函数目录" : "未匹配函数目录")}";

    private void FilterFunctions(object sender, TextChangedEventArgs e)
    {
        if (FunctionList != null) UpdateFunctionList();
    }

    private void UpdateFunctionList()
    {
        functionFilterRequest?.Cancel();
        functionFilterRequest = null;
        var query = FunctionSearch.Text.Trim();
        if (query.Length == 0)
        {
            SetFunctionList(manualChoice is { } manual ? [manual, .. functions] : functions);
            return;
        }

        functionFilterRequest = new CancellationTokenSource();
        Track(FilterFunctionListAsync(functions, manualChoice, query, functionFilterRequest));
    }

    private async Task FilterFunctionListAsync(FunctionChoice[] entries, FunctionChoice? manual, string query, CancellationTokenSource request)
    {
        var token = request.Token;
        var rvaQuery = query.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        try
        {
            await Task.Delay(120, token);
            var matches = await Task.Run(() =>
            {
                var found = new List<FunctionChoice>();
                if (manual != null && Matches(manual)) found.Add(manual);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (Matches(entry)) found.Add(entry);
                }
                return found;
            }, token);
            token.ThrowIfCancellationRequested();
            SetFunctionList(matches);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(functionFilterRequest, request)) functionFilterRequest = null;
            request.Dispose();
        }

        bool Matches(FunctionChoice choice) => choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            choice.Alias != null && choice.Directory.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (rvaQuery && choice.Address.StartsWith(query, StringComparison.OrdinalIgnoreCase)) ||
            choice.Entry?.Title.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            choice.Entry?.Category.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }

    private void SetFunctionList(IReadOnlyList<FunctionChoice> matches)
    {
        if (ReferenceEquals(FunctionList.ItemsSource, matches)) return;
        changingList = true;
        try
        {
            FunctionList.ItemsSource = matches;
            if (selection != null && FindChoiceIndex(matches, selection) is int position)
            {
                FunctionList.SelectedIndex = position;
                if (FunctionList.IsVisible) FunctionList.ScrollIntoView(matches[position]);
            }
        }
        finally { changingList = false; }
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || index == null) return;
        e.Handled = true;
        if (TryParseRva(FunctionSearch.Text, out uint address))
        {
            FunctionChosen?.Invoke();
            FollowAddress(address);
        }
        else if (FunctionList.Items.Count > 0) FunctionList.SelectedIndex = 0;
    }

    private void FunctionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (changingList || FunctionList.SelectedItem is not FunctionChoice choice) return;
        LeaveSignaturePage();
        if (ReferenceEquals(selection, choice)) return;
        FunctionChosen?.Invoke();
        NavigationStatus.Text = "";
        RememberAddress();
        StartAnalysis(choice, choice.Rva, manual: choice.Entry == null || ReferenceEquals(choice, manualChoice), coalesce: true);
    }

    private void SelectedFunctionClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject sourceElement &&
            ItemsControl.ContainerFromElement(FunctionList, sourceElement) is ListBoxItem { IsSelected: true })
        {
            LeaveSignaturePage();
            FunctionChosen?.Invoke();
        }
    }

    private void FollowAddress(uint rva, bool remember = true)
    {
        if (index is not { } current || stopped) return;
        if (!current.TryMapRvaToFileOffset(rva, out _))
        {
            NavigationStatus.Text = $"RVA {Hex(rva)} 在当前 EXE 中没有对应的文件字节。";
            return;
        }
        NavigationStatus.Text = "";
        if (remember && CurrentAddress() != rva) RememberAddress();
        SelectPage(AssemblyTab);
        if (SelectAssemblyInstruction(rva)) return;
        var entry = current.FindFunction(rva);
        var choice = FindDirectoryEntry(entry?.Rva ?? rva);
        StartAnalysis(choice, rva, manual: choice?.Entry == null);
    }

    private FunctionChoice? FindDirectoryEntry(uint rva)
    {
        int lo = 0, hi = functions.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (functions[mid].Rva <= rva) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 && rva < functions[lo - 1].Directory.EndRva ? functions[lo - 1] : null;
    }

    private uint? CurrentAddress() => (AssemblyRows.SelectedItem as AssemblyRow)?.Instruction.Rva ?? analysis?.Entry.Rva;

    private void RememberAddress(uint? previousAddress = null)
    {
        if ((previousAddress ?? CurrentAddress()) is { } address && (!jumpHistory.TryPeek(out uint previous) || previous != address))
            jumpHistory.Push(address);
        BackButton.IsEnabled = jumpHistory.Count > 0;
    }

    private void BackFromJump(object sender, RoutedEventArgs e)
    {
        if (!jumpHistory.TryPop(out uint address)) return;
        BackButton.IsEnabled = jumpHistory.Count > 0;
        FollowAddress(address, remember: false);
    }

    private void StartAnalysis(FunctionChoice? choice, uint rva, bool manual, bool coalesce = false)
    {
        if (index is not { } current || stopped) return;
        if (analysis == null && analysisRequest != null)
        {
            analysisRequest.Cancel();
            FunctionHeading.Visibility = Visibility.Collapsed;
        }
        else
            ClearFunction();
        selection = choice;
        if (choice?.Entry is { } entry) ShowHeading(entry);
        SyncDirectorySelection();
        ReadStatus.Text = $"正在读取 {Hex(rva)} 的指令…";
        analysisRequest = new CancellationTokenSource();
        Track(ReadAnalysisAsync(current, choice, rva, manual, coalesce, analysisRequest));
    }

    private async Task ReadAnalysisAsync(ClientFunctionIndex current, FunctionChoice? choice, uint rva,
        bool manual, bool coalesce, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            if (coalesce) await Task.Delay(50, token);
            var known = manual ? null : choice?.Entry;
            var result = await Task.Run(() => known == null ? current.DisassembleManual(rva, token) : current.Disassemble(known, token), token);
            await Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            if (manual && choice == null)
            {
                selection = manualChoice = DescribeChoice(new(result.Entry.Rva, result.Entry.EndRva, result.Entry.Name), result.Entry);
                UpdateFunctionList();
            }
            ShowAnalysis(current, result, rva);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            ReadStatus.Text = $"无法读取 {Hex(rva)} 的汇编 · {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(analysisRequest, request)) analysisRequest = null;
            request.Dispose();
        }
    }

    private void ShowHeading(ClientFunctionEntry entry)
    {
        string name = LocalSymbolName(entry.Rva) ?? entry.Name;
        FunctionTitle.Text = entry.Category == "手工地址" ? name : entry.Title;
        FunctionCodeRange.Text = $"{name} · RVA {Hex(entry.Rva)}–{Hex(entry.EndRva)}";
        FunctionFileOffset.Text = Hex(entry.FileOffset);
        var choice = FindDirectoryEntry(entry.Rva);
        var nameSource = LocalSymbolName(entry.Rva) != null ? "本地命名" :
            choice is { } found && found.Rva == entry.Rva ? found.Directory.NameSource : null;
        FunctionNameSource.Text = nameSource == null ? "" : $" · 来源 {nameSource}";
        FunctionHeading.Visibility = Visibility.Visible;
    }

    private void AssemblyAddressMeasureChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement sample && AssemblyRvaColumn != null)
            AssemblyRvaColumn.MinWidth = Math.Max(130, Math.Ceiling(e.NewSize.Width + sample.Margin.Left + sample.Margin.Right) + 2);
    }

    private void ClearFunction()
    {
        analysisRequest?.Cancel();
        analysisRequest = null;
        ResetInstructionTooltips();
        ClearFunctionDetails();
        analysis = null;
        ResetComparisonResult();
        FunctionHeading.Visibility = Visibility.Collapsed;
        FunctionTabs.Visibility = Visibility.Collapsed;
        foreach (var page in pages.Values) page.Visibility = Visibility.Collapsed;
        ClearCppPseudocode();
        AssemblyRows.ItemsSource = null;
        AssemblyBranches.SetInstructions(null);
        CallRows.ItemsSource = null;
        EvidencePage.Clear();
        ClearFlow();
    }

    private void ShowAnalysis(ClientFunctionIndex current, ClientFunctionAnalysis result, uint rva)
    {
        analysis = result;
        ShowHeading(result.Entry);
        FunctionTabs.Visibility = Visibility.Visible;
        ReadStatus.Text = "";
        LoadCppPseudocode(result);
        PopulateAssemblyAndCalls(result);
        EvidencePage.Text = string.Join(Environment.NewLine, [
            $"函数  {result.Entry.Name}",
            $"构建  {BuildText(current)}",
            $"SHA-256  {current.Sha256}",
            $"PE 时间戳  {Hex(current.TimeDateStamp)}",
            $"首选加载基址  {Hex(current.ImageBase)}",
            $"RVA  [{Hex(result.Entry.Rva)}, {Hex(result.Entry.EndRva)})",
            $"文件偏移  {Hex(result.Entry.FileOffset)}",
            "",
            result.Entry.Evidence,
            result.Entry.EntrySignature.Length == 0 ? "" : $"入口签名  {result.Entry.EntrySignature}",
            BuildSignatureEvidence(current, result.Entry.Rva)
        ]);
        ShowPage();
        if (!SelectAssemblyInstruction(rva))
        {
            var containing = AssemblyRows.Items.OfType<AssemblyRow>().LastOrDefault(row => row.Instruction.Rva <= rva);
            if (containing != null) SelectAssemblyInstruction(containing.Instruction.Rva);
            NavigationStatus.Text = $"RVA {Hex(rva)} 没有对应的已解码指令。";
        }
    }

    private void PopulateAssemblyAndCalls(ClientFunctionAnalysis result)
    {
        if (index is not { } current) return;
        PrepareInstructionTooltips(current, result);
        AssemblyRows.ItemsSource = result.Instructions.Select(instruction => new AssemblyRow(instruction, current, LocalSymbolName)
        {
            Comment = GetAssemblyComment(instruction.Rva)
        }).ToArray();
        AssemblyBranches.SetInstructions(result.Instructions);
        if (currentPage == "calls") PopulateCallRows(result);
    }

    private void CopyAssemblyRow(object sender, DataGridRowClipboardEventArgs e)
    {
        if (e.Item is not AssemblyRow row) return;
        var content = e.ClipboardRowContent;
        int column = content.FindIndex(cell => cell.Column == AssemblyInstructionColumn);
        if (column < 0) return;
        var parts = AssemblyNumberFormatIndex == 1 ? row.DecimalInstruction : row.HexInstruction;
        if (parts == null) return;
        content[column] = new DataGridClipboardCellContent(row, AssemblyInstructionColumn,
            string.Concat(parts.Select(part => part.Text)) + AssemblySyntaxText.CommentSuffix(row.Comment));
    }

    private void PopulateCallRows(ClientFunctionAnalysis result)
    {
        var callers = currentCallers ?? result.Callers;
        var incoming = callers.Select(site => new CallRow("被调用", site.Rva, result.Entry.Rva,
            LocalSymbolName(site.FunctionRva) ?? (string.IsNullOrWhiteSpace(site.FunctionName) ? Hex(site.FunctionRva) : site.FunctionName)));
        var outgoing = result.Instructions.Where(instruction => instruction.Flow is "Call" or "IndirectCall")
            .Select(instruction => new CallRow("调用", instruction.Rva, instruction.TargetRva,
                instruction.TargetRva is { } target
                    ? LocalSymbolName(target) ?? (FindDirectoryEntry(target) is { } directory && directory.Rva == target ? directory.Name : "未命名")
                    : "间接调用，目标未解析"));
        var calls = incoming.Concat(outgoing).ToArray();
        CallRows.ItemsSource = calls;
        CallsSummary.Text = currentCallers == null ? "正在读取直接调用点…" : calls.Length == 0
            ? "在已解码范围内未检出可核对的直接调用点。"
            : $"已解码的入口直接调用点 {callers.Count:N0} 个 · 本函数的调用指令 {calls.Length - callers.Count:N0} 条";
    }

    private void PageClicked(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        if (tab == AssemblyTab) FollowVisibleCppCaret();
        SelectPage(tab);
    }

    private void SelectPage(RadioButton tab)
    {
        tab.IsChecked = true;
        currentPage = (string)tab.Tag;
        ShowPage();
    }

    private void ShowPage()
    {
        foreach (var (name, page) in pages)
            page.Visibility = analysis != null && name == currentPage ? Visibility.Visible : Visibility.Collapsed;
        UpdateSignaturePage();
        if (analysis == null) return;
        if (currentPage == "calls") EnsureFunctionCallers(analysis);
        if (currentPage == "cpp") EnsureCppPseudocode();
        if (currentPage == "flow") ShowFlow(analysis);
        if (currentPage == "compare") EnsureComparison();
    }

    private bool SelectAssemblyInstruction(uint rva)
    {
        if (AssemblyRows.ItemsSource is not AssemblyRow[] rows) return false;
        int lo = 0, hi = rows.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            uint address = rows[mid].Instruction.Rva;
            if (address < rva) lo = mid + 1;
            else hi = mid;
        }
        if (lo == rows.Length || rows[lo].Instruction.Rva != rva) return false;
        AssemblyRows.SelectedIndex = lo;
        if (AssemblyRows.IsVisible) AssemblyRows.ScrollIntoView(rows[lo]);
        return true;
    }

    private bool CanNavigate(uint? rva) => rva is { } address && index?.TryMapRvaToFileOffset(address, out _) == true;

    private void OpenEntryBytes(object sender, RoutedEventArgs e)
    {
        var entry = analysis?.Entry ?? selection?.Entry;
        if (entry != null) RequestBytes(entry.Rva, entry.FileOffset);
    }

    private void RequestBytes(uint rva, long fileOffset) =>
        NavigateRequested?.Invoke(this, new ExeFunctionNavigateEventArgs(rva, fileOffset));

    private void InstructionSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = AssemblyRows.SelectedItem as AssemblyRow;
        AssemblyBytesButton.IsEnabled = row != null;
        AssemblyTargetButton.IsEnabled = AssemblyTargetBytesButton.IsEnabled = CanNavigate(row?.Instruction.TargetRva);
        ShowCppForInstruction(row?.Instruction.Rva);
    }

    private void OpenInstructionBytes(object sender, RoutedEventArgs e)
    {
        if (AssemblyRows.SelectedItem is AssemblyRow row) RequestBytes(row.Instruction.Rva, row.Instruction.FileOffset);
    }

    private void OpenInstructionTarget(object sender, RoutedEventArgs e)
    {
        if (AssemblyRows.SelectedItem is AssemblyRow { Instruction.TargetRva: { } address } && CanNavigate(address)) FollowAddress(address);
    }

    private void OpenInstructionTargetBytes(object sender, RoutedEventArgs e)
    {
        if (AssemblyRows.SelectedItem is AssemblyRow { Instruction.TargetRva: { } rva } &&
            index?.TryMapRvaToFileOffset(rva, out var offset) == true)
            RequestBytes(rva, offset);
    }

    private void CallSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = CallRows.SelectedItem as CallRow;
        CallSiteButton.IsEnabled = CanNavigate(row?.Site);
        CallTargetButton.IsEnabled = CanNavigate(row?.Target);
    }

    private void OpenCallSite(object sender, RoutedEventArgs e)
    {
        if (CallRows.SelectedItem is CallRow row && CanNavigate(row.Site)) FollowAddress(row.Site);
    }

    private void OpenCallTarget(object sender, RoutedEventArgs e)
    {
        if (CallRows.SelectedItem is CallRow { Target: { } address } && CanNavigate(address)) FollowAddress(address);
    }

    private static bool ClickedRow(DataGrid grid, MouseButtonEventArgs e) =>
        e.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(grid, element) is DataGridRow;

    private void AssemblyDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClickedRow(AssemblyRows, e)) OpenInstructionTarget(sender, e);
    }

    private void CallDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClickedRow(CallRows, e)) OpenCallSite(sender, e);
    }

    private void AssemblyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !AssemblyTargetButton.IsEnabled) return;
        e.Handled = true;
        OpenInstructionTarget(sender, e);
    }

    private void AssemblyContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.CursorLeft >= 0)
        {
            if (AssemblyRows.InputHitTest(Mouse.GetPosition(AssemblyRows)) is not DependencyObject element ||
                ItemsControl.ContainerFromElement(AssemblyRows, element) is not DataGridRow { DataContext: AssemblyRow row })
            {
                e.Handled = true;
                return;
            }
            AssemblyRows.SelectedItem = row;
        }
        if (AssemblyRows.SelectedItem is AssemblyRow selected)
            PopulateGameDataMenu(AssemblyGameDataMenu, [selected.Instruction.Rva]);
        else
            e.Handled = true;
    }

    private void EditAssemblyCommentClicked(object sender, RoutedEventArgs e)
    {
        if (AssemblyRows.SelectedItem is AssemblyRow row) UpdateAssemblyComment(row);
    }

    private void UpdateAssemblyComment(AssemblyRow row)
    {
        CloseInstructionTooltip();
        if (EditAssemblyComment(row.Instruction.Rva)) row.Comment = GetAssemblyComment(row.Instruction.Rva);
    }

    private void CallKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !CallSiteButton.IsEnabled) return;
        e.Handled = true;
        OpenCallSite(sender, e);
    }

    private void SyncDirectorySelection()
    {
        if (selection == null || ReferenceEquals(FunctionList.SelectedItem, selection) ||
            FunctionList.ItemsSource is not IReadOnlyList<FunctionChoice> matches ||
            FindChoiceIndex(matches, selection) is not int position) return;
        changingList = true;
        try
        {
            FunctionList.SelectedIndex = position;
            if (FunctionList.IsVisible) FunctionList.ScrollIntoView(selection);
        }
        finally { changingList = false; }
    }

    private int? FindChoiceIndex(IReadOnlyList<FunctionChoice> matches, FunctionChoice choice)
    {
        int lo = 0, hi = matches.Count;
        if (hi > 0 && ReferenceEquals(matches[0], manualChoice))
        {
            if (ReferenceEquals(choice, manualChoice)) return 0;
            lo = 1;
        }
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            var entry = matches[mid];
            if (entry.Rva == choice.Rva) return ReferenceEquals(entry, choice) ? mid : null;
            if (entry.Rva < choice.Rva) lo = mid + 1;
            else hi = mid;
        }
        return null;
    }

    private static bool TryParseRva(string text, out uint address)
    {
        var value = text.AsSpan().Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        return uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
    }

    private static string Hex(uint value) => $"0x{value:X}";
    private static string Hex(long value) => $"0x{value:X}";
    private static string Hex(ulong value) => $"0x{value:X}";
}
