using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private enum ImageAlignment { KeepVisible, UpperViewport, Header }

    private readonly record struct ImageLocation(uint? Rva, long? Offset = null)
    {
        public bool? SectionHeader { get; init; }
        public ImageAlignment Alignment { get; init; }
    }
    private ClientFunctionIndex.ImageListing? imageListing;
    private ImageRows? imageRows;
    private string? executablePath;
    private ImageLocation? deferredImageLocation;
    private bool deferredImageSelect = true;
    private readonly Stack<ImageLocation> imageBack = new(), imageForward = new();
    private int imageTopRow;
    private bool changingImageLocation;
    private DispatcherOperation? imageSelectionUpdate;
    private uint? pendingCppAnchor;
    private Popup? imageDetails;

    internal event Action<uint, uint, string>? CppDocumentRequested;
    internal event Action<uint?, long?>? ImageDocumentRequested;
    internal event Action<uint, string>? CompareDocumentRequested;
    internal FrameworkElement ImageActions => ExeActions;
    internal bool TryOpenCppFind() => CppEditor.TryOpenDocumentFind();

    private sealed class ImageRows(
        int sourceCount, IReadOnlyDictionary<int, ClientImageFoldRegion> collapsed,
        Func<ImageRows, int, AssemblyRow> create) : IList, INotifyCollectionChanged
    {
        private ImageRowProjection projection = new(sourceCount, collapsed.Values);
        private readonly AssemblyRow?[] window = new AssemblyRow?[512];
        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public int Count => projection.Count;
        public bool IsReadOnly => true;
        public bool IsFixedSize => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;

        public AssemblyRow RowAt(int row)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(row);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Count);
            int original = SourceIndexAt(row);
            int slot = original % window.Length;
            if (window[slot] is not { } value || value.SourceImageIndex != original)
                window[slot] = value = create(this, original);
            return value;
        }

        public bool IsCollapsed(int sourceRow) => collapsed.ContainsKey(sourceRow);

        public void RefreshFolds()
        {
            projection = new(sourceCount, collapsed.Values);
            foreach (var row in window)
                if (row is { IsFunctionDeclaration: true } or { IsSectionDeclaration: true }) row.RefreshImageFoldState();
            CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Reset));
        }

        public int SourceIndexAt(int visibleRow) => projection.SourceIndexAt(visibleRow);
        public int VisibleIndexOf(int sourceRow) => projection.VisibleIndexOf(sourceRow);
        public int VisibleAnchorOf(int sourceRow) => projection.VisibleAnchorOf(sourceRow);
        public int IndexOf(object? value) => value is AssemblyRow row && row.ImageOwner == this ? VisibleIndexOf(row.SourceImageIndex) : -1;
        public void RefreshSymbols()
        {
            foreach (var row in window)
                row?.RefreshSymbols();
        }
        public bool Contains(object? value) => IndexOf(value) >= 0;
        public void CopyTo(Array array, int index) { for (int i = 0; i < Count; i++) array.SetValue(RowAt(i), index + i); }
        public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return RowAt(i); }
        object? IList.this[int index] { get => RowAt(index); set => throw new NotSupportedException(); }
        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    private void BindImage(ClientFunctionIndex current, ClientFunctionIndex.ImageListing listing)
    {
        imageListing = listing;
        RefreshCppReferenceLink();
        if (!imageFoldStates.TryGetValue(current.Sha256, out var collapsed))
            imageFoldStates.Add(current.Sha256, collapsed = []);
        collapsedImageRegions = collapsed;
        ResetImageBranches();
        EndAssemblyDrag();
        ClearAssemblyTextSelection();
        imageRows = new ImageRows(listing.Count, collapsed, (rows, originalIndex) =>
        {
            var row = listing[originalIndex];
            var instruction = row.Instruction ?? new ClientFunctionInstruction(row.Rva ?? 0, row.FileOffset ?? -1, row.Bytes,
                row.Text, "Data", null, null);
            return new AssemblyRow(instruction, current, LocalSymbolName)
            {
                ImageOwner = rows, SourceImageIndex = originalIndex, ImageRow = row,
                Comment = row.Instruction != null ? GetAssemblyComment(instruction.Rva) : GetImageDataComment(row),
                NumberRadices = row.Instruction != null ? assemblyRadices.GetValueOrDefault(instruction.Rva) : null
            };
        });
        AssemblyRows.ItemsSource = imageRows;
        AssemblyBranches.SetImageSource(ReadImageBranches);
        QueueImageHeaderUpdate();
        ShowPage();
    }

    internal void SetExecutablePath(string path)
    {
        if (string.Equals(executablePath, path, StringComparison.OrdinalIgnoreCase)) return;
        executablePath = path;
        ResetExecutable();
    }

    internal void OpenAtFileOffset(long offset) => NavigateVisibleImage(new(null, offset));

    private void NavigateVisibleImage(ImageLocation location, bool remember = true)
    {
        if (currentPage == "cpp" && ImageDocumentRequested != null)
            ImageDocumentRequested(location.Rva, location.Offset);
        else OpenImageLocation(location with { Alignment = ImageAlignment.UpperViewport }, remember);
    }

    internal void FocusExecutableListing()
    {
        pendingCppAnchor = null;
        pendingCppView = null;
        deferredAddress = null;
        SelectPage("assembly");
        if (AssemblyRows.IsVisible) AssemblyRows.Focus();
    }

    internal Action CaptureImageView()
    {
        var address = SelectedImageLocation();
        bool selected = AssemblyRows.SelectedIndex >= 0;
        string? hash = index?.Sha256;
        int? top = imageRows is { Count: > 0 } source ? source.SourceIndexAt(Math.Clamp(imageTopRow, 0, source.Count - 1)) : null;
        double horizontal = ImageScroller()?.HorizontalOffset ?? 0;
        var back = imageBack.Reverse().ToArray();
        var forward = imageForward.Reverse().ToArray();
        return () =>
        {
            if (address is not { } location) return;
            imageBack.Clear();
            imageForward.Clear();
            foreach (var value in back) imageBack.Push(value);
            foreach (var value in forward) imageForward.Push(value);
            OpenImageLocation(location, remember: false, select: selected);
            if (top is int sourceTop && index?.Sha256 == hash && imageRows is { } rows && ImageScroller() is { } scroll)
            {
                scroll.ScrollToVerticalOffset(rows.VisibleAnchorOf(sourceTop));
                scroll.ScrollToHorizontalOffset(horizontal);
            }
        };
    }

    internal Action CaptureCppView()
    {
        int caret = CppEditor.CaretOffset;
        double vertical = CppEditor.VerticalOffset, horizontal = CppEditor.HorizontalOffset;
        return () =>
        {
            void Restore()
            {
                CppEditor.CaretOffset = Math.Min(caret, CppEditor.Document.TextLength);
                CppEditor.ScrollToVerticalOffset(vertical);
                CppEditor.ScrollToHorizontalOffset(horizontal);
            }
            if (CppEditor.Document.TextLength != 0) Restore();
            else pendingCppView = Restore;
        };
    }

    private Action? pendingCppView;

    private void OpenImageLocation(ImageLocation location, bool remember = true, bool select = true)
    {
        if (stopped) return;
        if (imageListing == null || imageRows == null)
        {
            deferredImageLocation = location;
            deferredImageSelect = select;
            EnsureIndex();
            return;
        }
        int sourceRow = location.Rva is uint rva ? imageListing.FindRva(rva) : imageListing.FindFileOffset(location.Offset!.Value);
        if (sourceRow < 0)
        {
            MainWindow.Notify(this, "地址超出当前 EXE 的映像或文件范围。");
            return;
        }
        var previousLocation = remember ? SelectedImageLocation() : null;
        if (location.SectionHeader is bool sectionHeader)
        {
            var region = sectionHeader ? imageListing.FindSectionRegion(sourceRow) : imageListing.FindFunctionRegion(sourceRow);
            if (region is { } declaration && declaration.Rva == location.Rva) sourceRow = declaration.HeaderRow;
        }
        var row = RevealImageRow(sourceRow);
        if (selectedAuxiliarySymbol?.NeedsReview == true) selectedAuxiliarySymbol = null;
        if (previousLocation is { } previous && previous != RowLocation(row))
        {
            imageBack.Push(previous);
            imageForward.Clear();
        }
        CloseImageDetails();
        SelectPage("assembly");
        changingImageLocation = true;
        try
        {
            AssemblyRows.SelectedItem = select ? row : null;
            ScrollAssemblyRowIntoView(row, location.Alignment);
        }
        finally { changingImageLocation = false; }
        var previousSymbol = FunctionList.SelectedItem;
        UpdateImageFunction(row, analyze: true);
        if (select && FunctionList.SelectedItem is { } symbol && !Equals(symbol, previousSymbol))
            DirectoryScroll.Reveal(FunctionList, symbol);
        UpdateImageActions();
        QueueImageHeaderUpdate();
    }

    private ImageLocation? SelectedImageLocation()
    {
        if (imageRows is not { Count: > 0 } rows) return null;
        var row = AssemblyRows.SelectedItem as AssemblyRow ?? rows.RowAt(Math.Clamp(imageTopRow, 0, rows.Count - 1));
        if (row.ImageRow?.IsRichColumnHeader == true) row = rows.RowAt(row.ImageIndex - 1);
        return RowLocation(row);
    }

    private static ImageLocation RowLocation(AssemblyRow row) => row.ImageRow switch
    {
        { FunctionDeclaration: { } function } => new(function.Rva) { SectionHeader = false },
        { SectionDeclaration: uint rva } => new(rva) { SectionHeader = true },
        _ => new(row.ImageRow?.Rva, row.ImageRow?.FileOffset)
    };

    private static uint? AssemblyCodeAddress(AssemblyRow? row) => row is { IsInstruction: true } ? row.Instruction.Rva :
        row?.ImageRow?.FunctionDeclaration?.Rva;

    private ScrollViewer? ImageScroller() => AssemblyRows.Template?.FindName("DG_ScrollViewer", AssemblyRows) as ScrollViewer;

    private void ScrollAssemblyRowIntoView(AssemblyRow row, ImageAlignment alignment = ImageAlignment.KeepVisible)
    {
        int visibleRow = row.ImageIndex;
        if (visibleRow >= 0 && alignment != ImageAlignment.KeepVisible && ImageScroller() is { ViewportHeight: > 0 } scroll)
        {
            double contextRows = alignment == ImageAlignment.Header ? (row.IsFunctionDeclaration ? 1 : 0) :
                Math.Clamp(Math.Floor(scroll.ViewportHeight / 5), 2, 8);
            scroll.ScrollToVerticalOffset(Math.Max(0, visibleRow - contextRows));
            return;
        }
        if (visibleRow > 0 && imageRows is { } rows)
            AssemblyRows.ScrollIntoView(rows.RowAt(Math.Max(0, visibleRow - 2)));
        AssemblyRows.ScrollIntoView(row);
    }

    private void ImageScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (imageRows == null || e.VerticalChange == 0) return;
        imageTopRow = Math.Clamp((int)e.VerticalOffset, 0, imageRows.Count - 1);
        QueueImageHeaderUpdate();
        if (AssemblyRows.SelectedItem == null) QueueImageSelectionUpdate();
    }

    private void QueueImageSelectionUpdate()
    {
        if (changingImageLocation || imageRows == null || stopped || imageSelectionUpdate is { Status: DispatcherOperationStatus.Pending }) return;
        imageSelectionUpdate = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            imageSelectionUpdate = null;
            if (imageRows is not { Count: > 0 } rows || stopped) return;
            var row = AssemblyRows.SelectedItem as AssemblyRow ?? rows.RowAt(Math.Clamp(imageTopRow, 0, rows.Count - 1));
            UpdateImageFunction(row, analyze: true);
        });
    }

    private void UpdateImageFunction(AssemblyRow? row, bool analyze)
    {
        uint? address = AssemblyCodeAddress(row);
        var choice = address is { } rva ? FindDirectoryEntry(rva) : null;
        if (changingImageLocation || currentPage != "assembly") return;
        if (selectedAuxiliarySymbol is { NeedsReview: false } selected &&
            (row?.ImageRow?.Rva ?? address) != selected.Rva)
            selectedAuxiliarySymbol = null;
        if (choice == null)
        {
            selection = null;
            if (selectedAuxiliarySymbol != null) SyncDirectorySelection();
            else
            {
                changingList = true;
                try { FunctionList.SelectedIndex = -1; }
                finally { changingList = false; }
            }
            if (analysis != null || analysisRequest != null) ClearFunction();
        }
        else if (analyze && (analysis?.Entry.Rva != choice.Rva && (!ReferenceEquals(selection, choice) || analysisRequest == null)))
            StartAnalysis(choice, address!.Value, manual: choice.Entry == null, coalesce: true);
        else
        {
            selection = choice;
            SyncDirectorySelection();
        }
    }

    private void NavigateImageBack(object sender, RoutedEventArgs e) => MoveImageHistory(imageBack, imageForward);
    private void NavigateImageForward(object sender, RoutedEventArgs e) => MoveImageHistory(imageForward, imageBack);

    private void MoveImageHistory(Stack<ImageLocation> from, Stack<ImageLocation> to)
    {
        if (!from.TryPop(out var location)) return;
        if (SelectedImageLocation() is { } previous) to.Push(previous);
        OpenImageLocation(location with { Alignment = ImageAlignment.UpperViewport }, remember: false);
    }

    private void UpdateImageActions()
    {
        ImageBackButton.IsEnabled = imageBack.Count > 0;
        ImageForwardButton.IsEnabled = imageForward.Count > 0;
        ImageResetWidthsButton.Visibility = ImageSearchButton.Visibility = ImageBackButton.Visibility = ImageForwardButton.Visibility = currentPage == "cpp"
            ? Visibility.Collapsed : Visibility.Visible;
        ImageEvidenceButton.IsEnabled = index != null;
        ImageFlowButton.IsEnabled = ImageCompareButton.IsEnabled = analysis != null;
    }

    private void ImageAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || imageRows == null) return;
        if (referencePeek?.IsOpen == true) referencePeek.IsOpen = false;
        else if (assemblyTextRange != null) ClearAssemblyTextSelection();
        else if (AssemblyRows.SelectedItem != null) AssemblyRows.SelectedItem = null;
        else return;
        e.Handled = true;
    }

    private void OpenAddressJump()
    {
        if (index == null) return;
        var field = new TextBox { MinWidth = 220, Tag = "十六进制地址或文件偏移" };
        InputMethod.SetIsInputMethodEnabled(field, false);
        field.SetResourceReference(StyleProperty, "SearchTextBox");
        var kind = new ComboBox { MinWidth = 105, Margin = new Thickness(0, 0, 4, 0), ItemsSource = new[] { "自动", "VA", "RVA", "文件偏移" }, SelectedIndex = 0 };
        kind.SetResourceReference(StyleProperty, "PreviewToolbarComboBox");
        var form = new DockPanel();
        DockPanel.SetDock(kind, Dock.Left);
        form.Children.Add(kind);
        form.Children.Add(field);
        var panel = new StackPanel();
        panel.Children.Add(form);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        panel.Children.Add(error);
        var popup = ShowImageDetails(ExeActions, panel);
        field.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || index is not { } current) return;
            e.Handled = true;
            if (!TryReadImageLocation(field.Text, kind.SelectedIndex, current.ImageBase, out var location))
            {
                error.Text = "请输入当前 EXE 的 VA、RVA 或文件偏移。";
                error.Visibility = Visibility.Visible;
                return;
            }
            popup.IsOpen = false;
            NavigateVisibleImage(location);
        };
        popup.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => field.Focus());
    }

    private static bool TryReadImageLocation(string text, int kind, ulong imageBase, out ImageLocation location)
    {
        location = default;
        text = text.Trim();
        int separator = text.IndexOf(':');
        if (separator > 0)
        {
            kind = text[..separator].Trim().ToUpperInvariant() switch
            {
                "VA" => 1, "RVA" => 2, "OFFSET" or "OFF" or "文件偏移" => 3, _ => -1
            };
            if (kind < 0) return false;
            text = text[(separator + 1)..].Trim();
        }
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (!ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)) return false;
        if (kind == 3)
        {
            if (value > long.MaxValue) return false;
            location = new(null, (long)value);
            return true;
        }
        if (kind == 1 || kind == 0 && value >= imageBase)
        {
            if (value < imageBase) return false;
            value -= imageBase;
        }
        if (value > uint.MaxValue) return false;
        location = new((uint)value);
        return true;
    }

    private void PopulateAddressCopyMenu(AssemblyRow? row, DependencyObject? hit)
    {
        ImageAddressCopy.Items.Clear();
        ImageAddressCopy.Visibility = Visibility.Collapsed;
        if (row?.ImageRow is not { } entry || hit != null && SqPackBrowser.FindAncestor<DataGridCell>(hit)?.Column != AssemblyRvaColumn) return;
        if (entry.Rva is uint rva && index is { } current)
        {
            ImageAddressCopy.Items.Add(PathTreeView.CopyMenuItem(this, "复制 VA", $"{current.ImageBase + rva:X}"));
            ImageAddressCopy.Items.Add(PathTreeView.CopyMenuItem(this, "复制 RVA", Hex(rva)));
        }
        if (entry.FileOffset is long offset)
            ImageAddressCopy.Items.Add(PathTreeView.CopyMenuItem(this, "复制文件偏移", Hex(offset)));
        if (ImageAddressCopy.Items.Count > 0) ImageAddressCopy.Visibility = Visibility.Visible;
    }

    private Popup ShowImageDetails(UIElement anchor, FrameworkElement content)
    {
        CloseImageDetails();
        var border = new Border { Child = content, Padding = new Thickness(8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        border.SetResourceReference(Border.BackgroundProperty, "WorkspaceSurface");
        border.SetResourceReference(Border.BorderBrushProperty, "Border");
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, Child = border, StaysOpen = false,
            AllowsTransparency = true };
        border.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
        imageDetails = popup;
        popup.Closed += (_, _) => { if (ReferenceEquals(imageDetails, popup)) imageDetails = null; };
        popup.IsOpen = true;
        return popup;
    }

    private void CloseImageDetails() { if (imageDetails != null) imageDetails.IsOpen = false; }

    private void OpenImageEvidence(object sender, RoutedEventArgs e)
    {
        if (index is not { } current || sender is not UIElement anchor) return;
        string text = analysis != null ? EvidencePage.Text : $"构建 {current.Build}\nSHA-256 {current.Sha256}\n映像基址 {Hex(current.ImageBase)}";
        if (AssemblyRows.SelectedItem is AssemblyRow { ImageRow.VirtualTable: { } table })
            text += $"\n{table.Name}\n{DescribeVirtualTableExtent(table)}";
        if (SelectedImageLocation()?.Rva is uint rva && current.FindSymbolLocation(rva) != null && rva != analysis?.Entry.Rva)
        {
            string evidence = BuildSignatureEvidence(current, rva);
            if (evidence.Length > 0) text += $"\nRVA {Hex(rva)}\n\n{evidence}";
        }
        var details = new TextBox { Text = text,
            IsReadOnly = true, Width = 480, MaxHeight = 440, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ShowImageDetails(anchor, details);
    }

    private void OpenImageFlow(object sender, RoutedEventArgs e)
    {
        if (analysis is not { } active || sender is not UIElement anchor) return;
        ShowFlow(active);
        ShowImagePane(anchor, FlowPage);
    }

    private void OpenImageCalls(object sender, RoutedEventArgs e)
    {
        if (analysis is not { } active) return;
        PopulateCallRows(active);
        EnsureFunctionCallers(active);
        ShowImagePane(ExeActions, CallsPage);
    }

    private void ShowImagePane(UIElement anchor, FrameworkElement pane)
    {
        CloseImageDetails();
        if (pane.Parent is not Panel parent) return;
        int position = parent.Children.IndexOf(pane);
        parent.Children.RemoveAt(position);
        var host = new Grid { Width = Math.Clamp(ActualWidth - 45, 380, 900), Height = Math.Clamp(ActualHeight - 90, 260, 580) };
        host.Children.Add(pane);
        pane.Visibility = Visibility.Visible;
        var popup = ShowImageDetails(anchor, host);
        popup.Closed += (_, _) =>
        {
            host.Children.Remove(pane);
            pane.Visibility = Visibility.Collapsed;
            parent.Children.Insert(position, pane);
        };
    }

    private void OpenImageCompare(object sender, RoutedEventArgs e)
    {
        if (analysis is { } active) CompareDocumentRequested?.Invoke(active.Entry.Rva, LocalSymbolName(active.Entry.Rva) ?? active.Entry.Name);
    }

    internal void OpenCppDocument(uint function, uint anchor)
    {
        pendingCppAnchor = anchor;
        if (analysis?.Entry.Rva == function)
        {
            SelectPage("cpp");
            pendingCppAnchor = null;
            ShowCppForInstruction(anchor);
            return;
        }
        if (index == null || imageRows == null)
        {
            SelectPage("cpp");
            deferredAddress = function;
            EnsureIndex();
            return;
        }
        var choice = FindDirectoryEntry(function);
        StartAnalysis(choice, function, manual: choice?.Entry == null);
        SelectPage("cpp");
        ShowCppStatus("正在读取函数…");
    }
}
