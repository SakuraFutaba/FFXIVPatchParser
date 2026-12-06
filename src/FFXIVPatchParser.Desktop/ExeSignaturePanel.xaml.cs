using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeSignaturePanel : UserControl
{
    private enum Category { All, Functions, Data, Unresolved }
    private sealed record FilterChoice(Category Category, string Label);

    private sealed record SignatureRow(ClientSignatureResult Result)
    {
        public string Kind => Result.Kind switch
        {
            "Function" => "函数",
            "StaticAddress" => "静态地址",
            "VirtualTable" => "虚表",
            _ => Result.Kind
        };

        public string Status => Result.Status switch
        {
            "Resolved" => "已定位",
            "NoMatch" => "未命中",
            "Ambiguous" => "多个候选",
            "InvalidTarget" => "目标待核对",
            _ => Result.Status
        };

        public string Address => FormatRva(Result.TargetRva);
        public string DirectoryState => Address.Length > 0 ? Address : Status;
    }

    private ClientFunctionIndex? index;
    private SignatureRow[] rows = [];
    private ClientSignatureResult? selectedResult;
    private bool updatingFilters;
    private bool updatingRows;

    internal FrameworkElement Directory => SignatureDirectory;
    internal TextBox SearchBox => SignatureFilter;
    internal Panel FilterOptions { get; }
    internal bool HasFilterOptions => CategoryFilter.SelectedIndex > 0;
    internal event Action? FilterOptionsChanged;
    internal event Action? ResultChosen;
    internal event Action<uint, bool>? OpenAddressRequested;

    public ExeSignaturePanel()
    {
        InitializeComponent();
        SignatureLayout.Children.Remove(SignatureDirectory);
        SignatureFilters.Children.Remove(CategoryFilter);
        CategoryFilter.Margin = default;
        CategoryFilter.Width = 145;
        FilterOptions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children = { CategoryFilter } };
        CategoryFilter.ItemsSource = new FilterChoice[]
        {
            new(Category.All, "全部签名"), new(Category.Functions, "已定位函数"),
            new(Category.Data, "静态符号"), new(Category.Unresolved, "需复核")
        };
        CategoryFilter.SelectedIndex = 0;
    }

    internal QuickSearch QuickSignatures() => WorkspaceQuickSources.Rows(rows,
        row => row.Result.Name, row => $"{row.Address} · {row.Status}", row =>
        {
            SelectResult(row.Result);
            ResultChosen?.Invoke();
        });

    internal Action CaptureView()
    {
        var selected = selectedResult;
        string query = SignatureFilter.Text;
        int category = CategoryFilter.SelectedIndex;
        var scroll = FindSignatureScroller(SignatureRows);
        double top = scroll?.VerticalOffset ?? 0, left = scroll?.HorizontalOffset ?? 0;
        double evidenceTop = SignatureEvidence.VerticalOffset;
        return () =>
        {
            updatingFilters = true;
            try
            {
                CategoryFilter.SelectedIndex = category;
                SignatureFilter.Text = query;
            }
            finally { updatingFilters = false; }
            selectedResult = selected == null ? null : rows.FirstOrDefault(row => row.Result.Name == selected.Name &&
                row.Result.Pattern == selected.Pattern)?.Result;
            ApplyFilter(selectedResult, revealSelection: false);
            _ = Dispatcher.InvokeAsync(() =>
            {
                SignatureEvidence.ScrollToVerticalOffset(evidenceTop);
                if (FindSignatureScroller(SignatureRows) is not { } restoredScroll) return;
                restoredScroll.ScrollToVerticalOffset(top);
                restoredScroll.ScrollToHorizontalOffset(left);
            }, DispatcherPriority.Loaded);
        };
    }

    private static ScrollViewer? FindSignatureScroller(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindSignatureScroller(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    internal void SetIndex(ClientFunctionIndex? next)
    {
        if (ReferenceEquals(index, next)) return;
        index = next;
        rows = next?.Signatures.OrderBy(result => result.TargetRva == null)
            .ThenBy(result => result.TargetRva).ThenBy(result => result.Name, StringComparer.Ordinal)
            .Select(result => new SignatureRow(result)).ToArray() ?? [];
        selectedResult = null;
        updatingFilters = true;
        try
        {
            CategoryFilter.SelectedIndex = 0;
            SignatureFilter.Clear();
        }
        finally { updatingFilters = false; }
        ApplyFilter(null);
    }

    internal void SelectResult(ClientSignatureResult result)
    {
        selectedResult = result;
        updatingFilters = true;
        try
        {
            CategoryFilter.SelectedIndex = 0;
            SignatureFilter.Text = result.Name;
        }
        finally { updatingFilters = false; }
        ApplyFilter(result);
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter(selectedResult);
    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyFilter(selectedResult);
        if (!updatingFilters) FilterOptionsChanged?.Invoke();
    }
    private ClientSignatureResult? Selected => (SignatureRows?.SelectedItem as SignatureRow)?.Result;

    private void ApplyFilter(ClientSignatureResult? selected, bool revealSelection = true)
    {
        if (updatingFilters || SignatureRows == null) return;
        var category = (CategoryFilter.SelectedItem as FilterChoice)?.Category ?? Category.All;
        string query = SignatureFilter.Text.Trim();
        var matches = rows.Where(row => MatchesCategory(row.Result, category) &&
            (query.Length == 0 || Contains(row.Result.Name) || Contains(row.Result.Pattern) || Contains(row.Address) ||
             row.Result.MatchRvas.Any(rva => Contains(FormatRva(rva))))).ToArray();
        updatingRows = true;
        try
        {
            SignatureRows.ItemsSource = matches;
            SignatureRows.SelectedItem = selected == null ? null : matches.FirstOrDefault(row => ReferenceEquals(row.Result, selected));
        }
        finally { updatingRows = false; }
        if (revealSelection && SignatureRows.SelectedItem is { } row) DirectoryScroll.Reveal(SignatureRows, row);
        EmptyResult.Text = matches.Length == 0
            ? rows.Length == 0 ? "当前客户端没有可显示的签名结果。" : "没有匹配的签名。"
            : "";

        bool Contains(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesCategory(ClientSignatureResult result, Category category) => category switch
    {
        Category.Functions => result.Status == "Resolved" && result.Kind == "Function",
        Category.Data => result.Status == "Resolved" && result.Kind != "Function",
        Category.Unresolved => result.Status != "Resolved",
        _ => true
    };

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SignatureEvidence == null) return;
        var row = SignatureRows.SelectedItem as SignatureRow;
        var result = row?.Result;
        SignatureTitle.Text = result?.Name ?? "";
        SignatureState.Text = row == null ? "请选择签名查看定位证据。" : $"{row.Kind} · {row.Status}";
        OpenTargetButton.Content = result?.Kind switch
        {
            "Function" => "打开函数",
            null => "打开目标",
            _ => "打开目标地址"
        };
        OpenTargetButton.IsEnabled = result is { Status: "Resolved", TargetRva: not null };
        OpenMatchButton.IsEnabled = result is { MatchRvas.Count: 1 } &&
            index?.TryMapRvaToFileOffset(result.MatchRvas[0], out _) == true;
        if (result == null)
        {
            SignatureEvidence.Clear();
            return;
        }

        string[] aliases = result.TargetRva is { } resolvedRva && index != null
            ? index.FindSymbolNames(resolvedRva).Where(name => name != result.Name).ToArray() : [];
        string source = result.SourceLine > 0 ? $"{result.Source}:{result.SourceLine}" : result.Source;
        SignatureEvidence.Text = string.Join(Environment.NewLine, new[]
        {
            result.Evidence, result.Pattern, source,
            index?.SignatureCommit is { Length: > 0 } commit ? "FFXIVClientStructs " + commit : "",
            result.TargetRva is { } targetRva ? "目标 RVA " + FormatRva(targetRva) : "",
            result.Offsets.Count > 0 ? "上游相对位移 " + string.Join(" → ", result.Offsets) : "",
            !result.Offsets.SequenceEqual(result.AppliedOffsets) ? "实际相对位移 " + string.Join(" → ", result.AppliedOffsets) : "",
            FormatRvas("匹配 RVA", result.MatchRvas),
            result.Status == "Resolved" ? "" : FormatRvas("候选目标 RVA", result.CandidateTargetRvas),
            aliases.Length > 0 ? "同址名称 " + string.Join("、", aliases) : ""
        }.Where(line => !string.IsNullOrWhiteSpace(line)));
        if (!updatingRows)
        {
            selectedResult = result;
            ResultChosen?.Invoke();
        }
    }

    private void OpenTarget(object sender, RoutedEventArgs e) => OpenSelectedTarget();

    private void SelectedSignatureClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(SignatureRows, element) is ListBoxItem { IsSelected: true })
            ResultChosen?.Invoke();
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(SignatureRows, element) is ListBoxItem)
            OpenSelectedTarget();
    }

    private void OpenRowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !OpenTargetButton.IsEnabled) return;
        e.Handled = true;
        OpenSelectedTarget();
    }

    private void OpenSelectedTarget()
    {
        if (Selected is not { Status: "Resolved", TargetRva: { } target } result) return;
        OpenAddressRequested?.Invoke(target, result.Kind == "Function");
    }

    private void OpenMatch(object sender, RoutedEventArgs e)
    {
        if (Selected is { MatchRvas.Count: 1 } result) OpenAddressRequested?.Invoke(result.MatchRvas[0], false);
    }

    private static string FormatRva(uint? value) => value is { } rva ?
        "0x" + rva.ToString("X", CultureInfo.InvariantCulture) : "";

    private static string FormatRvas(string label, IReadOnlyList<uint> values)
    {
        if (values.Count == 0) return "";
        string addresses = string.Join("、", values.Take(24).Select(value => FormatRva(value)));
        return values.Count <= 24 ? $"{label} {addresses}" : $"{label} {addresses}，另有 {values.Count - 24:N0} 处";
    }
}
