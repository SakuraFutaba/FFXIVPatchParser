using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private FunctionChoice[] auxiliarySymbols = [];
    private FunctionChoice? selectedAuxiliarySymbol;
    private readonly ComboBox symbolOriginFilter = new() { MinWidth = 85 };
    private readonly ComboBox symbolKindFilter = new() { MinWidth = 80 };
    private readonly CheckBox symbolReviewFilter = new() { Content = "需复核", VerticalAlignment = VerticalAlignment.Center };

    internal Panel DirectoryOptions { get; }
    internal event Action? DirectoryOptionsChanged;
    internal bool HasDirectoryOptions =>
        symbolOriginFilter.SelectedIndex > 0 || symbolKindFilter.SelectedIndex > 0 || symbolReviewFilter.IsChecked == true;

    private Panel CreateDirectoryOptions()
    {
        Configure(symbolOriginFilter, "符号来源", ["全部来源", "FFCS 签名", "data.yml", "人工核验", "未命名"]);
        Configure(symbolKindFilter, "符号类型", ["全部类型", "函数", "虚表", "实例指针", "静态数据", "只读常量", "全局变量"]);
        symbolReviewFilter.ToolTip = "仅显示尚未确认位置的符号";
        symbolReviewFilter.Checked += SymbolFilterChanged;
        symbolReviewFilter.Unchecked += SymbolFilterChanged;
        var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        options.Children.Add(symbolOriginFilter);
        options.Children.Add(symbolKindFilter);
        options.Children.Add(symbolReviewFilter);
        return options;

        void Configure(ComboBox combo, string label, string[] items)
        {
            AutomationProperties.SetName(combo, label);
            combo.Margin = new Thickness(0, 0, 4, 0);
            combo.ItemsSource = items;
            combo.SelectedIndex = 0;
            combo.SelectionChanged += SymbolFilterChanged;
        }
    }

    private FunctionChoice ApplySymbolAlias(FunctionChoice choice) =>
        choice.NeedsReview ? choice : choice with { Alias = LocalSymbolName(choice.Rva) };

    private void UpdateAuxiliarySymbolNames(uint rva)
    {
        FunctionChoice[]? updated = null;
        for (int i = 0; i < auxiliarySymbols.Length; i++)
        {
            var item = auxiliarySymbols[i];
            if (item.NeedsReview || item.Rva != rva) continue;
            var renamed = ApplySymbolAlias(item);
            (updated ??= (FunctionChoice[])auxiliarySymbols.Clone())[i] = renamed;
            if (ReferenceEquals(selectedAuxiliarySymbol, item)) selectedAuxiliarySymbol = renamed;
        }
        if (updated != null) auxiliarySymbols = updated;
    }

    private void SymbolFilterChanged(object sender, RoutedEventArgs e)
    {
        if (index != null && FunctionList != null) UpdateFunctionList();
        DirectoryOptionsChanged?.Invoke();
    }

    private static bool MatchesSymbolFilter(FunctionChoice choice, int origin, int kind, bool review)
    {
        if (kind > 0 && (kind == 4 ? choice.SymbolKind < 4 : kind != choice.SymbolKind) ||
            review && !choice.NeedsReview) return false;
        string? provenance = choice.Directory.NameSource;
        return origin switch
        {
            1 => provenance?.Contains("FFCS", StringComparison.OrdinalIgnoreCase) == true,
            2 => provenance?.Contains("data.yml", StringComparison.OrdinalIgnoreCase) == true,
            3 => provenance?.Contains("人工", StringComparison.Ordinal) == true || choice.Entry != null,
            4 => string.IsNullOrWhiteSpace(provenance) && choice.Entry == null && choice.Alias == null,
            _ => true
        };
    }

    private static FunctionChoice[] BuildAuxiliarySymbols(ClientFunctionIndex index, CancellationToken token)
    {
        var primary = index.DirectoryFunctions.ToDictionary(entry => entry.Rva, entry => entry.Name);
        var symbols = new Dictionary<(string Name, uint? Address, int Kind), FunctionChoice>();
        var transferredKinds = new Dictionary<(string Name, uint? Address), int>();
        foreach (var result in index.TransferredSymbols)
        {
            token.ThrowIfCancellationRequested();
            int kind = KindOf(result.Kind, result.Name);
            transferredKinds.TryAdd((result.Name, result.TargetRva), kind);
            Add(result.Name, result.TargetRva, kind, result.Origin,
                Review(result.TargetRva, result.Evidence, result.Candidates));
        }
        foreach (var result in index.Signatures)
        {
            token.ThrowIfCancellationRequested();
            int kind = KindOf(result.Kind, result.Name);
            if (kind == 4 && transferredKinds.TryGetValue((result.Name, result.TargetRva), out var observedKind))
                kind = observedKind;
            Add(result.Name, result.TargetRva, kind, "FFCS 签名",
                Review(result.TargetRva, result.Evidence, result.CandidateTargetRvas));
        }
        return symbols.Values.OrderBy(item => item.Rva).ThenBy(item => item.Name, StringComparer.Ordinal).ToArray();

        static string? Review(uint? address, string evidence, IReadOnlyList<uint> candidates) => address != null ? null :
            candidates.Count == 0 ? evidence : evidence + "\n候选 RVA " + string.Join("、", candidates.Take(8).Select(Hex));

        void Add(string name, uint? address, int kind, string origin, string? evidence = null)
        {
            if (kind == 1 && address is uint rva && primary.GetValueOrDefault(rva) == name) return;
            var key = (name, address, kind);
            if (symbols.TryGetValue(key, out var existing))
            {
                if (!string.Equals(existing.Directory.NameSource, origin, StringComparison.Ordinal))
                    symbols[key] = existing with
                    {
                        Directory = existing.Directory with
                        {
                            NameSource = string.Join(" · ", (existing.Directory.NameSource + " · " + origin)
                                .Split(" · ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                                .Distinct(StringComparer.Ordinal))
                        },
                        ReviewEvidence = address == null ? existing.ReviewEvidence + "\n" + evidence : null
                    };
                return;
            }
            var directory = new ClientFunctionDirectoryEntry(address ?? uint.MaxValue, address ?? uint.MaxValue, name) { NameSource = origin };
            symbols.Add(key, new(directory) { Auxiliary = true, SymbolKind = kind, ReviewEvidence = evidence });
        }
    }

    private static int KindOf(string kind, string name) => kind switch
    {
        "Function" or "VirtualMethod" => 1,
        "VirtualTable" => 2,
        "Instance" => 3,
        "Constant" => 5,
        "Global" => 6,
        "StaticAddress" when name.EndsWith(".Instance", StringComparison.Ordinal) ||
            name.EndsWith(".Instances", StringComparison.Ordinal) => 3,
        _ => 4
    };
}
