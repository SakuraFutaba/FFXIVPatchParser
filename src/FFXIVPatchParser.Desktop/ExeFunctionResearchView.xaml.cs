using System.ComponentModel;
using System.Globalization;
using System.IO;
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
        nameof(AssemblyNumberFormatIndex), typeof(int), typeof(ExeFunctionResearchView),
        new PropertyMetadata(1, (sender, _) => ((ExeFunctionResearchView)sender).ClearAssemblyTextSelection()));

    public int AssemblyNumberFormatIndex
    {
        get => (int)GetValue(AssemblyNumberFormatIndexProperty);
        set => SetValue(AssemblyNumberFormatIndexProperty, value);
    }

    private sealed record FunctionChoice(ClientFunctionDirectoryEntry Directory, ClientFunctionEntry? Entry = null, string? Alias = null)
    {
        public int SymbolKind { get; init; } = 1;
        public bool Auxiliary { get; init; }
        public string? ReviewEvidence { get; init; }
        public bool NeedsReview => ReviewEvidence != null;
        public string DirectoryState => NeedsReview ? "需复核" : SymbolKind switch
        {
            2 => "虚表", 3 => "实例", 5 => "常量", 6 => "全局", 4 => "静态", _ => ""
        };
        public string Name => Alias ?? Directory.Name;
        public uint Rva => Directory.Rva;
        public string Address => NeedsReview ? "" : Hex(Rva);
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
        public string DirectoryToolTip => NeedsReview ? $"{Name} · 需复核\n{ReviewEvidence}" :
            string.IsNullOrEmpty(Directory.NameSource) ? $"{Name} · {Address}" : $"{Name} · {Address} · {Directory.NameSource}";
    }

    private sealed class AssemblyRow(ClientFunctionInstruction instruction, ClientFunctionIndex? index = null,
        Func<uint, string?>? resolveName = null) : INotifyPropertyChanged
    {
        private const string HeaderAssignment = " = ";
        private static readonly int DosFieldNameWidth = "e_res2[0..7]".Length;
        private static readonly int PeFieldNameWidth = "MajorOperatingSystemVersion".Length;
        private static readonly int HeaderValueWidth = "0x140000000 ".Length;
        private string? comment;
        private string? machineCode;
        private IReadOnlyList<ClientInstructionToken>? hexInstruction, decimalInstruction, machineTokens;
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

        public ClientImageRow? ImageRow { get; init; }
        public bool IsFunctionDeclaration => ImageRow?.FunctionDeclaration != null;
        public bool IsSectionDeclaration => ImageRow?.SectionDeclaration != null;
        public int ImageIndex => ImageOwner?.VisibleIndexOf(SourceImageIndex) ?? -1;
        public int SourceImageIndex { get; init; } = -1;
        public bool IsImageRegionCollapsed => ImageOwner?.IsCollapsed(SourceImageIndex) == true;
        public void RefreshImageFoldState() => PropertyChanged?.Invoke(this, new(nameof(IsImageRegionCollapsed)));
        public ImageRows? ImageOwner { get; init; }
        public bool IsInstruction => ImageRow == null || ImageRow.Instruction != null;

        public string Address => ImageRow == null ? Hex(Instruction.Rva) : ImageRow.Rva is { } rva && Index != null
            ? $"{Index.ImageBase + rva:X}" : ImageRow.FileOffset is { } offset ? $"+{offset:X}" : "";
        public string MachineCode => machineCode ??= FormatMachineCode(Instruction.Bytes);
        public string CommentPrefix => ImageRow is { Field: not null } or { DosInstruction: not null } ? "; " : "  ; ";
        public IReadOnlyDictionary<int, CodeNumberRadix>? NumberRadices { get; set; }
        public IReadOnlyList<ClientInstructionToken>? HexInstruction => hexInstruction ??= FormatWithReferences(true);
        public IReadOnlyList<ClientInstructionToken>? DecimalInstruction => decimalInstruction ??= FormatWithReferences(false);
        public IReadOnlyList<ClientInstructionToken>? MachineTokens => machineTokens ??=
            (IsInstruction ? Instruction : ImageRow?.DosInstruction) is { } code ? Index?.FormatMachineBytes(code) :
                [new(MachineCode, ClientInstructionTokenKind.Text)];

        private IReadOnlyList<ClientInstructionToken>? FormatWithReferences(bool hex)
        {
            var tokens = FormatTokens(hex);
            if (tokens == null || ImageRow == null) return tokens;
            if (ImageRow.JumpCount > 0)
                tokens = [.. tokens, new("  ", ClientInstructionTokenKind.Text),
                    new($"{ImageRow.JumpCount:N0} 处跳转", ClientInstructionTokenKind.JumpCount)];
            return ImageRow.ReferenceCount is int count
                ? [.. tokens, new("  ", ClientInstructionTokenKind.Text),
                    new($"{count:N0} 处引用", ClientInstructionTokenKind.ReferenceCount)] : tokens;
        }

        private IReadOnlyList<ClientInstructionToken>? FormatTokens(bool hex)
        {
            if (!IsInstruction)
            {
                var data = ImageRow!;
                if (data.SectionDeclaration != null)
                    return [new(data.Section, ClientInstructionTokenKind.Keyword)];
                if (data.FunctionDeclaration is { } declaration)
                    return [new(resolveName?.Invoke(declaration.Rva) ?? declaration.Name, ClientInstructionTokenKind.FunctionSymbol),
                        new(":", ClientInstructionTokenKind.Punctuation)];
                if (Index?.FormatImagePointer(data, resolveName) is { } pointer)
                    return data.StartsRegion ? [.. pointer, new("  ; " + data.Section, ClientInstructionTokenKind.Text)] : pointer;
                if (data.DosInstruction is { } dos && Index is { } indexSource)
                {
                    var dosTokens = indexSource.FormatDosInstruction(dos);
                    int commentColumn = DosFieldNameWidth + HeaderAssignment.Length + HeaderValueWidth;
                    int padding = Math.Max(1, commentColumn - dosTokens.Sum(token => token.Text.Length));
                    return [.. dosTokens, new(new string(' ', padding), ClientInstructionTokenKind.Text)];
                }
                if (data.IsRichColumnHeader) return FormatRichColumns(null);
                if (data.RichEntry is { } rich) return FormatRichColumns(rich);
                if (data.Field is { } field)
                {
                    var valueKind = field.Type.StartsWith("char", StringComparison.Ordinal)
                        ? ClientInstructionTokenKind.String : ClientInstructionTokenKind.Number;
                    bool dosHeader = data.FileOffset < 0x40;
                    int valueWidth = Math.Max(HeaderValueWidth, field.Value.Length + 1);
                    int nameWidth = dosHeader ? DosFieldNameWidth : PeFieldNameWidth;
                    if (field.Name == "TimeDateStamp") nameWidth -= valueWidth - HeaderValueWidth;
                    return
                    [
                        new(field.Name.PadRight(Math.Max(field.Name.Length, nameWidth)), ClientInstructionTokenKind.Field),
                        new(HeaderAssignment, ClientInstructionTokenKind.Punctuation),
                        new(field.Value.PadRight(valueWidth), valueKind)
                    ];
                }
                var kind = data.IsAscii ? ClientInstructionTokenKind.String : ClientInstructionTokenKind.Text;
                if (data.IsStringLiteral) return [new(data.DataValue ?? data.Text, ClientInstructionTokenKind.String, data.Rva)];
                if (data is { DataSymbol: { } label, DataValue: { } value, Rva: uint address })
                    return [label with { Text = resolveName?.Invoke(address) ?? label.Text },
                        new("  ", ClientInstructionTokenKind.Text), new(value, kind)];
                string text = data.DefaultComment is { } note && data.Text.EndsWith("  ; " + note, StringComparison.Ordinal)
                    ? data.Text[..^(note.Length + 4)] : data.Text;
                if (data.Section == "HEADER" &&
                    (text.StartsWith("DanS · ", StringComparison.Ordinal) || text.StartsWith("Rich · ", StringComparison.Ordinal)))
                    return FormatRichBoundary(text);
                return data.StartsRegion ? [new(text, kind), new("  ; " + data.Section, ClientInstructionTokenKind.Text)] : [new(text, kind)];
            }
            var tokens = Index?.FormatInstruction(Instruction, hex, resolveName, ClientFunctionIndex.DefaultInstructionOperandColumn,
                showMemoryInitialValue: ImageRow != null);
            if (tokens != null && ImageRow != null)
                for (int i = 0; i < tokens.Length; i++)
                    if (tokens[i] is { Kind: ClientInstructionTokenKind.Address, AddressRva: { } rva })
                        tokens[i] = tokens[i] with { Text = $"0x{Index!.ImageBase + rva:X}" };
            tokens = FormatAssemblyNumbers(tokens, NumberRadices);
            if (tokens == null) return null;
            if (ImageRow is { StartsRegion: true } region) tokens = [.. tokens, new("  ; " + region.Section, ClientInstructionTokenKind.Text)];
            return tokens;
        }

        private static ClientInstructionToken[] FormatRichColumns(ClientRichHeaderEntry? entry)
        {
            const int toolWidth = 14, buildWidth = 5, countWidth = 5, studioWidth = 20, msvcWidth = 11;
            if (entry == null)
            {
                string text = "Tool".PadRight(toolWidth) + "Product".PadRight(8) +
                    "Build".PadRight(buildWidth + 3) + "Count".PadRight(countWidth + 2) +
                    "Visual Studio".PadRight(studioWidth + 2) + "MSVC".PadRight(msvcWidth + 2) + "CompID";
                return [new(text, ClientInstructionTokenKind.Keyword)];
            }
            return
            [
                new((entry.Tool ?? "Unknown").PadRight(toolWidth), ClientInstructionTokenKind.Type),
                new($"0x{entry.ProductId:X4}", ClientInstructionTokenKind.Number),
                new($"  {entry.Build,buildWidth}", ClientInstructionTokenKind.Number),
                new("  ×", ClientInstructionTokenKind.Punctuation),
                new($"{entry.Count,countWidth}", ClientInstructionTokenKind.Number),
                new($"  {entry.VisualStudio,-studioWidth}", ClientInstructionTokenKind.Keyword),
                new($"  {entry.ToolVersion,-msvcWidth}", ClientInstructionTokenKind.Number),
                new($"  0x{entry.CompId:X8}", ClientInstructionTokenKind.Number)
            ];
        }

        private static ClientInstructionToken[] FormatRichBoundary(string text)
        {
            var tokens = new List<ClientInstructionToken>();
            foreach (string word in text.Split(' '))
            {
                if (tokens.Count > 0) tokens.Add(new(" ", ClientInstructionTokenKind.Text));
                var kind = word switch
                {
                    "DanS" or "Rich" or "Header" or "XOR" => ClientInstructionTokenKind.Keyword,
                    "校验不符，重算值" => ClientInstructionTokenKind.String,
                    _ when word.Length > 0 && char.IsAsciiDigit(word[0]) => ClientInstructionTokenKind.Number,
                    _ => ClientInstructionTokenKind.Text
                };
                tokens.Add(new(word, kind));
            }
            return tokens.ToArray();
        }

        public void RefreshSymbols()
        {
            hexInstruction = decimalInstruction = null;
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

            bool group = bytes.Length > 16;
            return string.Create(bytes.Length + bytes.Length / 2 - 1 + (group ? 1 : 0), bytes, static (text, hex) =>
            {
                int position = 0;
                for (int i = 0; i < hex.Length; i += 2)
                {
                    if (i != 0) text[position++] = ' ';
                    if (i == 16) text[position++] = ' ';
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
        InitializeCppStickyDeclaration();
        DirectoryOptions = CreateDirectoryOptions();
        AttachCodeHoverEvents();
        AssemblyBranches.Attach(AssemblyRows);
        AssemblyRows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ImageScrolled));
        AssemblyRows.PreviewKeyDown += ImageAddressKeyDown;
        AddHandler(AssemblySyntaxText.ReferenceRequestedEvent, new RoutedEventHandler(ImageReferencesRequested));
        AddHandler(AssemblySyntaxText.JumpRequestedEvent, new RoutedEventHandler(ImageReferencesRequested));
        InitializeAssemblyTextSelection();
        InitializeSignaturePanel();
        FunctionLayout.Children.Remove(FunctionDirectoryPane);
        pages = new()
        {
            ["assembly"] = AssemblyPage, ["calls"] = CallsPage, ["evidence"] = EvidencePage,
            ["flow"] = FlowPage,
            ["cpp"] = CppPage, ["signatures"] = SignaturePanel
        };
        ClearFunction();
        ReadStatus.Text = "连接游戏目录后可读取客户端函数。";
    }

    public void SetSource(LocalGameSource? next)
    {
        if (ReferenceEquals(source, next)) return;
        ResetCodeHistory();
        SetReferenceCardSource(null);
        source = next;
        executablePath = next == null ? null : Path.Combine(Path.GetDirectoryName(next.SqPackPath)!, "ffxiv_dx11.exe");
        ResetExecutable();
    }

    private void ResetExecutable()
    {
        instructionCardCache.Clear();
        indexRequest?.Cancel();
        indexRequest = null;
        indexLoad = null;
        analysisLoad = null;
        functionFilterRequest?.Cancel();
        functionFilterRequest = null;
        SignaturePanel.SetIndex(null);
        cachedCallers.Clear();
        cachedCallerEntries.Clear();
        CloseImageDetails();
        imageSelectionUpdate?.Abort();
        imageSelectionUpdate = null;
        imageListing = null;
        imageRows = null;
        collapsedImageRegions = [];
        QueueImageHeaderUpdate();
        AssemblyBranches.SetImageSource(null);
        ResetImageBranches();
        imageTopRow = 0;
        deferredImageLocation = null;
        cppLocation = null;
        index = null;
        assemblyRadices.Clear();
        localNames = [];
        localAddresses.Clear();
        originalCppNames.Clear();
        stopped = false;
        deferredAddress = null;
        functions = [];
        auxiliarySymbols = [];
        selectedAuxiliarySymbol = null;
        manualChoice = null;
        selection = null;
        SetFunctionList([]);
        ClearFunction();
        SelectPage("assembly");
        FunctionSearch.Clear();
        FunctionSearch.IsEnabled = false;
        NavigationStatus.Text = "";
        ReadStatus.Text = executablePath == null ? "连接游戏目录后可读取客户端 EXE。" : "";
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
        cppIdCommentRequest?.Cancel();
        imageSelectionUpdate?.Abort();
        imageSelectionUpdate = null;
        ResetInstructionTooltips();
        StopFunctionDetails();
        return Task.WhenAll(reads.ToArray());
    }

    public void OpenAtRva(uint rva)
    {
        if (executablePath != null) { NavigateVisibleImage(new(rva)); return; }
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
        if (stopped || (!IsVisible && !FunctionDirectoryPane.IsVisible && !signatureBrowserActive) || executablePath is not { } path ||
            index != null || indexRequest != null) return;
        ReadStatus.Text = "正在读取客户端 EXE 和构建指纹…";
        indexRequest = new CancellationTokenSource();
        indexLoad = ReadIndexAsync(path, indexRequest);
        Track(indexLoad);
    }

    private async Task ReadIndexAsync(string path, CancellationTokenSource request)
    {
        var token = request.Token;
        var game = GameForExecutable(path);
        try
        {
            var (result, listing, entries, symbols) = await Task.Run(() =>
            {
                var loadedIndex = ClientFunctionIndex.Open(path, token, connectedBuild: game?.GameVersion, game: game);
                var named = loadedIndex.Functions.ToDictionary(entry => entry.Rva);
                var choices = loadedIndex.DirectoryFunctions.Select(entry => new FunctionChoice(entry, named.GetValueOrDefault(entry.Rva))).ToArray();
                return (loadedIndex, loadedIndex.BuildImageListing(token), choices, BuildAuxiliarySymbols(loadedIndex, token));
            }, token);
            token.ThrowIfCancellationRequested();
            index = result;
            LoadLocalSymbolNames();
            auxiliarySymbols = localNames.Count == 0 ? symbols : symbols.Select(ApplySymbolAlias).ToArray();
            FunctionSearch.IsEnabled = true;
            functions = localNames.Count == 0 ? entries : entries.Select(entry => localNames.TryGetValue(entry.Rva, out string? name)
                ? entry with { Alias = name } : entry).ToArray();
            UpdateSignaturePage();
            ReadStatus.Text = "";
            UpdateFunctionList();
            BindImage(result, listing);
            if (currentPage == "cpp" && cppLocation is { } target)
            {
                deferredAddress = null;
                OpenCppDocument(target.Function, target.Instruction);
            }
            else if (deferredImageLocation is { } location)
            {
                deferredImageLocation = null;
                OpenImageLocation(location, remember: false, select: deferredImageSelect);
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
        int origin = symbolOriginFilter.SelectedIndex, kind = symbolKindFilter.SelectedIndex;
        bool review = symbolReviewFilter.IsChecked == true;
        if (query.Length == 0 && origin <= 0 && kind <= 0 && !review)
        {
            SetFunctionList(manualChoice is { } manual ? [manual, .. functions, .. auxiliarySymbols] :
                auxiliarySymbols.Length == 0 ? functions : [.. functions, .. auxiliarySymbols]);
            return;
        }

        functionFilterRequest = new CancellationTokenSource();
        Track(FilterFunctionListAsync(functions, auxiliarySymbols, manualChoice, query, origin, kind, review, functionFilterRequest));
    }

    private async Task FilterFunctionListAsync(FunctionChoice[] entries, FunctionChoice[] symbols, FunctionChoice? manual,
        string query, int origin, int kind, bool review, CancellationTokenSource request)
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
                foreach (var entry in symbols)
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

        bool Matches(FunctionChoice choice) => MatchesSymbolFilter(choice, origin, kind, review) &&
            (choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            choice.Alias != null && choice.Directory.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (rvaQuery && choice.Address.StartsWith(query, StringComparison.OrdinalIgnoreCase)) ||
            choice.Entry?.Title.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            choice.Entry?.Category.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
    }

    private void SetFunctionList(IReadOnlyList<FunctionChoice> matches)
    {
        if (ReferenceEquals(FunctionList.ItemsSource, matches)) return;
        changingList = true;
        try
        {
            FunctionList.ItemsSource = matches;
            if ((selectedAuxiliarySymbol ?? selection) is { } selected && FindChoiceIndex(matches, selected) is int position)
            {
                FunctionList.SelectedIndex = position;
                DirectoryScroll.Reveal(FunctionList, matches[position]);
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
        selectedAuxiliarySymbol = choice.Auxiliary ? choice : null;
        if (choice.NeedsReview) return;
        if (TryOpenDirectoryCpp(choice)) return;
        LeaveSignaturePage();
        FunctionChosen?.Invoke();
        if (imageRows != null || executablePath != null)
        {
            OpenImageLocation(new(choice.Rva) { Alignment = ImageAlignment.UpperViewport });
            return;
        }
        if (ReferenceEquals(selection, choice)) return;
        NavigationStatus.Text = "";
        StartAnalysis(choice, choice.Rva, manual: choice.Entry == null || ReferenceEquals(choice, manualChoice), coalesce: true);
    }

    private void SelectedFunctionClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject sourceElement &&
            ItemsControl.ContainerFromElement(FunctionList, sourceElement) is ListBoxItem { IsSelected: true })
        {
            if (FunctionList.SelectedItem is FunctionChoice choice && TryOpenDirectoryCpp(choice)) return;
            LeaveSignaturePage();
            FunctionChosen?.Invoke();
            if (imageRows != null && FunctionList.SelectedItem is FunctionChoice { NeedsReview: false } resolved)
                OpenImageLocation(new(resolved.Rva) { Alignment = ImageAlignment.UpperViewport });
        }
    }

    internal bool IsCppDocumentVisible => currentPage == "cpp";

    private bool TryOpenDirectoryCpp(FunctionChoice choice)
    {
        if (!IsCppDocumentVisible || choice.NeedsReview || choice.SymbolKind != 1 ||
            CppDocumentRequested is not { } openCpp) return false;
        openCpp(choice.Rva, null, choice.Name, false);
        return true;
    }

    private void FollowAddress(uint rva, bool remember = true, bool keepCpp = false)
    {
        if (executablePath != null && !keepCpp)
        {
            NavigateVisibleImage(new(rva), remember);
            return;
        }
        if (index is not { } current || stopped) return;
        if (!current.TryMapRvaToFileOffset(rva, out _))
        {
            NavigationStatus.Text = $"RVA {Hex(rva)} 在当前 EXE 中没有对应的文件字节。";
            return;
        }
        NavigationStatus.Text = "";
        if (!keepCpp) SelectPage("assembly");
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

    private uint? CurrentAddress() => imageRows != null ? SelectedImageLocation()?.Rva :
        (AssemblyRows.SelectedItem as AssemblyRow)?.Instruction.Rva ?? analysis?.Entry.Rva;

    private void StartAnalysis(FunctionChoice? choice, uint rva, bool manual, bool coalesce = false)
    {
        if (index is not { } current || stopped) return;
        if (analysis == null && analysisRequest != null)
        {
            analysisRequest.Cancel();
        }
        else
            ClearFunction();
        selection = choice;
        SyncDirectorySelection();
        if (imageRows == null) ReadStatus.Text = $"正在读取 {Hex(rva)} 的指令…";
        else if (currentPage == "cpp") ShowCppStatus("正在读取函数…");
        analysisRequest = new CancellationTokenSource();
        analysisLoad = ReadAnalysisAsync(current, choice, rva, manual, coalesce, analysisRequest);
        Track(analysisLoad);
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
            string error = $"无法读取 {Hex(rva)} 的函数 · {ex.Message}";
            if (imageRows == null) ReadStatus.Text = error;
            else if (currentPage == "cpp") ShowCppStatus(error);
        }
        finally
        {
            if (ReferenceEquals(analysisRequest, request)) analysisRequest = null;
            request.Dispose();
        }
    }

    private void ClearFunction()
    {
        analysisRequest?.Cancel();
        analysisRequest = null;
        ResetInstructionTooltips();
        ClearFunctionDetails();
        analysis = null;
        foreach (var page in pages.Values)
            if (!ReferenceEquals(page, AssemblyPage) || imageRows == null || currentPage != "assembly")
                page.Visibility = Visibility.Collapsed;
        ClearCppPseudocode();
        if (imageRows == null) AssemblyRows.ItemsSource = null;
        AssemblyBranches.SetInstructions(null);
        CallRows.ItemsSource = null;
        EvidencePage.Clear();
        ClearFlow();
        if (imageRows != null) ShowPage();
    }

    private void ShowAnalysis(ClientFunctionIndex current, ClientFunctionAnalysis result, uint rva)
    {
        analysis = result;
        RefreshCppReferenceLink();
        ReadStatus.Text = "";
        if (imageRows == null) LoadCppPseudocode(result);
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
        if (currentPage == "cpp") FocusRequestedCppEditor();
        if (imageRows == null && !SelectAssemblyInstruction(rva))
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
        if (imageListing is { } listing)
        {
            AssemblyBranches.SetInstructions(result.Instructions, listing.FindRva);
            if (currentPage == "calls" || CallsPage.IsVisible) PopulateCallRows(result);
            return;
        }
        AssemblyRows.ItemsSource = result.Instructions.Select(instruction => new AssemblyRow(instruction, current, LocalSymbolName)
        {
            Comment = GetAssemblyComment(instruction.Rva),
            NumberRadices = assemblyRadices.GetValueOrDefault(instruction.Rva)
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
            string.Concat(parts.Select(part => part.Text)) + AssemblySyntaxText.CommentSuffix(row.Comment, row.CommentPrefix));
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

    private void SelectPage(string page)
    {
        currentPage = page;
        ShowPage();
    }

    private void ShowPage()
    {
        foreach (var (name, page) in pages)
            if (page.Parent != null && (ReferenceEquals(page.Parent, AssemblyPage.Parent) || imageDetails == null))
                page.Visibility = name == currentPage && (analysis != null || name == "assembly" && imageRows != null ||
                    name == "cpp" && cppLocation != null || name == "signatures" && index != null) ? Visibility.Visible : Visibility.Collapsed;
        UpdateImageActions();
        UpdateSignaturePage();
        if (analysis == null) return;
        if (currentPage == "calls") EnsureFunctionCallers(analysis);
        if (currentPage == "cpp") EnsureCppPseudocode();
        if (currentPage == "flow") ShowFlow(analysis);
    }

    private bool SelectAssemblyInstruction(uint rva)
    {
        if (imageListing is { } listing && imageRows != null)
        {
            int position = listing.FindRva(rva);
            if (position < 0) return false;
            var row = RevealImageRow(position);
            changingImageLocation = true;
            try
            {
                AssemblyRows.SelectedItem = row;
                if (AssemblyRows.IsVisible) ScrollAssemblyRowIntoView(row);
            }
            finally { changingImageLocation = false; }
            return true;
        }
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

    private void RequestBytes(uint rva, long fileOffset) =>
        NavigateRequested?.Invoke(this, new ExeFunctionNavigateEventArgs(rva, fileOffset));

    private void InstructionSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = AssemblyRows.SelectedItem as AssemblyRow;
        if (currentPage != "cpp") ShowCppForInstruction(AssemblyCodeAddress(row));
        QueueImageSelectionUpdate();
    }

    private bool FollowAssemblyTarget(AssemblyRow row)
    {
        return NavigateAssemblyOperand(row, ResolveAssemblyOperand(row, null));
    }

    private bool NavigateAssemblyOperand(AssemblyRow row, uint? target)
    {
        if (target is not uint address || !(CanNavigate(address) || imageListing?.FindRva(address) >= 0)) return false;
        if (!ReferenceEquals(AssemblyRows.SelectedItem, row)) AssemblyRows.SelectedItem = row;
        FollowAddress(address);
        return true;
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
        if (e.ChangedButton != MouseButton.Left || AssemblySyntaxText.IsLocationLink(e.OriginalSource) ||
            AssemblyBranches.ContainsGutter(e.GetPosition(AssemblyBranches)) ||
            e.OriginalSource is not DependencyObject element || SqPackBrowser.FindAncestor<Button>(element) != null ||
            ItemsControl.ContainerFromElement(AssemblyRows, element) is not DataGridRow { DataContext: AssemblyRow row }) return;
        e.Handled = ActivateAssemblyRow(row, element);
    }

    private bool ActivateAssemblyRow(AssemblyRow row, DependencyObject hit)
    {
        bool instructionBody = row.IsInstruction && !IsJump(row.Instruction);
        if (NavigateAssemblyOperand(row, ResolveAssemblyOperand(row, hit, explicitOperand: instructionBody))) return true;
        if (!instructionBody || FindDirectoryEntry(row.Instruction.Rva) is not { } function) return false;
        if (!ReferenceEquals(AssemblyRows.SelectedItem, row)) AssemblyRows.SelectedItem = row;
        UpdateImageFunction(row, analyze: true);
        if (FunctionList.IsVisible && ReferenceEquals(FunctionList.SelectedItem, function))
            DirectoryScroll.Reveal(FunctionList, function);
        return true;
    }

    private void CallDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClickedRow(CallRows, e)) OpenCallSite(sender, e);
    }

    private void AssemblyKeyDown(object sender, KeyEventArgs e)
    {
        if (AssemblyRows.SelectedItem is not AssemblyRow row) return;
        if (Keyboard.Modifiers == ModifierKeys.None && (row.IsFunctionDeclaration || row.IsSectionDeclaration) &&
            (e.Key == Key.Enter || e.Key == (row.IsImageRegionCollapsed ? Key.Right : Key.Left)) &&
            ToggleImageRegion(row.SourceImageIndex)) e.Handled = true;
        else if (e.Key == Key.Enter && FollowAssemblyTarget(row)) e.Handled = true;
    }

    private void AssemblyContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        assemblyContextRow = null;
        DependencyObject? hit = null;
        if (e.CursorLeft >= 0)
        {
            hit = AssemblyRows.InputHitTest(Mouse.GetPosition(AssemblyRows)) as DependencyObject;
            if (hit == null || ItemsControl.ContainerFromElement(AssemblyRows, hit) is not DataGridRow { DataContext: AssemblyRow row })
            {
                e.Handled = true;
                return;
            }
            assemblyContextRow = row;
            if (!HasAssemblyTextSelectionAt(Mouse.GetPosition(AssemblyRows)) && AssemblyRows.SelectedIndex != AssemblyRows.Items.IndexOf(row))
            {
                ClearAssemblyTextSelection();
                AssemblyRows.SelectedItem = row;
            }
        }
        assemblyContextRow ??= AssemblyRows.SelectedItem as AssemblyRow;
        uint? target = assemblyContextRow is { } context ? ResolveAssemblyOperand(context, hit) : null;
        AssemblyOperandTarget.Tag = target;
        AssemblyOperandTarget.Visibility = target is uint address && (CanNavigate(address) || imageListing?.FindRva(address) >= 0)
            ? Visibility.Visible : Visibility.Collapsed;
        PopulateAddressCopyMenu(assemblyContextRow, hit);
        PopulateAssemblyNumberMenu(assemblyContextRow, hit);
        if (assemblyContextRow is { } selected)
            PopulateGameDataMenu(AssemblyGameDataMenu, selected.IsInstruction ? InstructionReferencesAt([selected.Instruction.Rva]) : []);
        else
            e.Handled = true;
    }

    private void EditAssemblyCommentClicked(object sender, RoutedEventArgs e)
    {
        if (assemblyContextRow is { } row) UpdateAssemblyComment(row);
    }

    private void UpdateAssemblyComment(AssemblyRow row)
    {
        CloseInstructionTooltip();
        if (row.IsInstruction)
        {
            if (EditAssemblyComment(row.Instruction.Rva)) row.Comment = GetAssemblyComment(row.Instruction.Rva);
        }
        else if (row.ImageRow is { } data && EditImageDataComment(data, row.Address))
            row.Comment = GetImageDataComment(data);
    }

    private void CallKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !CallSiteButton.IsEnabled) return;
        e.Handled = true;
        OpenCallSite(sender, e);
    }

    private void SyncDirectorySelection()
    {
        var selected = selectedAuxiliarySymbol ?? selection;
        if (selected == null || ReferenceEquals(FunctionList.SelectedItem, selected) ||
            FunctionList.ItemsSource is not IReadOnlyList<FunctionChoice> matches ||
            FindChoiceIndex(matches, selected) is not int position) return;
        changingList = true;
        try
        {
            FunctionList.SelectedIndex = position;
            if (FunctionList.IsVisible) FunctionList.ScrollIntoView(selected);
        }
        finally { changingList = false; }
    }

    private int? FindChoiceIndex(IReadOnlyList<FunctionChoice> matches, FunctionChoice choice)
    {
        if (choice.Auxiliary)
        {
            for (int i = matches.Count - 1; i >= 0 && matches[i].Auxiliary; i--)
                if (ReferenceEquals(matches[i], choice)) return i;
            return null;
        }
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
            if (entry.Auxiliary) { hi = mid; continue; }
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
