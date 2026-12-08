using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record InstructionHover(FrameworkElement Owner, uint Rva, InstructionCardKey Key, ToolTip ToolTip,
        ClientFunctionAnnotation[]? Group = null);
    private sealed record InstructionCard(GameActionDetail? Detail, BitmapSource? Icon, string? Label = null, BitmapSource? UnlockJobIcon = null);
    private readonly record struct InstructionCardKey(string Kind, uint Id);

    private readonly Dictionary<InstructionCardKey, InstructionCard?> instructionCardCache = [];
    private LocalGameSource? instructionCardSource;
    private Dictionary<uint, ClientFunctionAnnotation[]>? instructionReferences;
    private CancellationTokenSource? instructionReferenceRequest;
    private CancellationTokenSource? instructionCardRequest;
    private InstructionHover? instructionHover;

    private void PrepareInstructionTooltips(ClientFunctionIndex current, ClientFunctionAnalysis active)
    {
        ResetInstructionTooltips();
        if (active.Entry.Annotations.Count != 0)
            instructionReferences = active.Entry.Annotations.GroupBy(reference => reference.Rva)
                .ToDictionary(group => group.Key, group => group.ToArray());
        if (!current.CatalogMatched || stopped) return;
        instructionReferenceRequest = new CancellationTokenSource();
        Track(LoadInstructionReferencesAsync(current, active, instructionReferenceRequest));
    }

    private void AttachCodeHoverEvents()
    {
        InitializeCodeSemanticRanges();
        foreach (FrameworkElement element in new FrameworkElement[] { AssemblyRows, CppEditor, ImageStickyFunctionName })
        {
            element.MouseMove += CodeHoverMoved;
            element.MouseLeave += (_, _) => EndPointerHover();
            element.IsVisibleChanged += (_, e) => { if (e.NewValue is false) EndPointerHover(); };
            element.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => EndPointerHover()));
        }
        ImageStickyFunctionName.DataContextChanged += (_, _) => EndPointerHover();
        CppEditor.PreviewMouseLeftButtonDown += CppTableLinkClicked;
    }

    private void EndPointerHover()
    {
        assemblyHighlightCache = null;
        SetStickyFunctionHover(null);
        ClearCodePointerRanges();
        CancelNearbyReferences();
        CloseDefaultAssemblyTip();
        CloseInstructionTooltip();
    }

    private async Task LoadInstructionReferencesAsync(ClientFunctionIndex current, ClientFunctionAnalysis active,
        CancellationTokenSource request)
    {
        var token = request.Token;
        var game = source;
        var baseline = referenceCardSource;
        var side = executablePath is { } path ? GameForExecutable(path) : game;
        try
        {
            var (references, comments) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var resolved = current.ReadInstructionReferences(active, token);
                return (resolved.GroupBy(reference => reference.Rva).ToDictionary(group => group.Key, group => group.ToArray()),
                    PatchFunctionDiffView.ReadAssemblyReferences(resolved, baseline ?? game, side, token));
            }, token);
            if (!token.IsCancellationRequested && ReferenceEquals(index, current))
            {
                instructionReferences = references;
                if (ReferenceEquals(game, source) && ReferenceEquals(baseline, referenceCardSource))
                    SetAssemblyReferenceComments(comments);
                if (ReferenceEquals(analysis, active) && cppDocument is { IsReviewed: false } document)
                    StartCppIdComments(document);
                if (instructionHover?.Group != null) CloseInstructionTooltip();
                foreach (var view in new FrameworkElement[] { AssemblyRows, CppEditor })
                    if (Mouse.LeftButton != MouseButtonState.Pressed && view.IsMouseOver)
                    {
                        if (!ShowCodeHelpUnderPointer(view, Mouse.DirectlyOver)) UpdateCodeHover(view, Mouse.DirectlyOver);
                        if (ReferenceEquals(view, AssemblyRows)) UpdateAssemblyPointerRanges(Mouse.DirectlyOver);
                    }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            if (ReferenceEquals(instructionReferenceRequest, request)) instructionReferenceRequest = null;
            request.Dispose();
        }
    }

    private LocalGameSource? referenceCardSource;

    internal void SetReferenceCardSource(LocalGameSource? baseline)
    {
        if (ReferenceEquals(referenceCardSource, baseline)) return;
        CloseInstructionTooltip();
        referenceCardSource = baseline;
        instructionCardCache.Clear();
        if (cppDocument is { } document) StartCppIdComments(document);
    }

    private void ResetInstructionTooltips()
    {
        instructionReferenceRequest?.Cancel();
        instructionReferenceRequest = null;
        instructionReferences = null;
        if (assemblyReferenceComments.Count != 0) SetAssemblyReferenceComments([]);
        EndPointerHover();
        if (!ReferenceEquals(nearbyIndex, index) || !ReferenceEquals(instructionCardSource, source) || stopped)
        {
            nearbyReferences.Clear();
            nearbyIndex = index;
        }
        if (!ReferenceEquals(instructionCardSource, source) || source == null || stopped)
        {
            instructionCardSource = source;
            instructionCardCache.Clear();
        }
    }

    private void CloseInstructionTooltip()
    {
        CloseCodeHelp();
        var tip = instructionHover?.ToolTip;
        EndInstructionHover();
        if (tip != null) tip.IsOpen = false;
    }

    private void AssemblyInstructionToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not AssemblySyntaxText { DataContext: AssemblyRow row } owner) return;
        bool bytes = IsMachineText(owner);
        bool formattedHeader = row.ImageRow is { Field: not null } or { RichEntry: not null } or { DosInstruction: not null };
        bool pointerRow = row.ImageRow?.PointerTargetRva != null;
        if (Mouse.LeftButton == MouseButtonState.Pressed || AssemblySyntaxText.IsLocationLink(Mouse.DirectlyOver) ||
            Mouse.DirectlyOver is not Run hit || !ReferenceEquals(hit.Parent, owner) || !AssemblyHasSemanticHelp(owner, hit) ||
            !bytes && !row.IsInstruction && !formattedHeader && !pointerRow)
        { e.Handled = true; return; }
        if (instructionHover != null || codeHelpHover != null || AssemblyBranches.IsPointerOverBranch) { e.Handled = true; return; }
        var tooltip = owner.ToolTip as ToolTip ?? CreateCodeHover(owner, Rect.Empty);
        var pointer = Mouse.GetPosition(owner);
        tooltip.PlacementRectangle = new Rect(Math.Clamp(pointer.X, 0, owner.ActualWidth), 0, 1, owner.ActualHeight);
        owner.ToolTip = tooltip;
        defaultAssemblyTip = tooltip;
        if (bytes && !row.IsInstruction && row.ImageRow?.DosInstruction == null)
        {
            tooltip.Content = row.MachineCode;
            return;
        }
        if (formattedHeader || pointerRow)
        {
            var line = new AssemblySyntaxText
            {
                Segments = row.DecimalInstruction, Comment = row.Comment, CommentPrefix = row.CommentPrefix,
                FontFamily = owner.FontFamily, FontSize = owner.FontSize
            };
            FontPreferences.SetUseDisassemblyTypography(line, true);
            if (pointerRow && row.ImageRow is { PointerTargetRva: uint target } data && row.Index is { } current)
            {
                var pointerBody = new StackPanel { MaxWidth = 580 };
                pointerBody.Children.Add(line);
                if (data.VirtualTable is { } table)
                    pointerBody.Children.Add(InstructionTipText(DescribeVirtualTableExtent(table), new Thickness(0, 3, 0, 0)));
                if (data.VirtualSlot is { } slot)
                {
                    var slotText = $"槽 {slot.Index} · {slot.DeclaredName ?? slot.FallbackName}";
                    pointerBody.Children.Add(InstructionTipText(slotText, new Thickness(0, 3, 0, 0)));
                    if (!string.IsNullOrEmpty(slot.Prototype))
                        pointerBody.Children.Add(InstructionTipText(slot.Prototype, new Thickness(0, 3, 0, 0)));
                }
                pointerBody.Children.Add(InstructionTipText($"目标地址 0x{current.ImageBase + target:X}", new Thickness(0, 3, 0, 0)));
                tooltip.Content = pointerBody;
            }
            else tooltip.Content = line;
            return;
        }
        var body = new StackPanel { MaxWidth = 466 };
        var tokens = AssemblyNumberFormatIndex == 1 ? row.DecimalInstruction : row.HexInstruction;
        var text = tokens == null ? row.Instruction.Text : string.Concat(tokens.TakeWhile(token =>
            token.Kind != ClientInstructionTokenKind.MemoryValueLabel && !StartsAssemblyAnnotation(token.Text)).Select(token => token.Text)).TrimEnd();
        var heading = InstructionTipText(text);
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "DisassemblyFont");
        heading.SetResourceReference(TextBlock.FontSizeProperty, "DisassemblyFontSize");
        FontPreferences.SetUseDisassemblyTypography(heading, true);
        heading.FontWeight = FontWeights.SemiBold;
        body.Children.Add(heading);
        foreach (var line in AssemblyInstructionDescription.Describe(row.Instruction, AssemblyNumberFormatIndex != 1, row.Index))
            body.Children.Add(InstructionTipText(line, new Thickness(0, 3, 0, 0)));
        if (row.Comment is { Length: > 0 } comment)
            body.Children.Add(InstructionTipText(comment, new Thickness(0, 8, 0, 0)));

        tooltip.Content = body;
    }

    private static string DescribeVirtualTableExtent(ClientImageVirtualTable table) =>
        $"{(table.IsComplete ? "虚表长度" : "已确认长度")} · {table.SlotCount} 槽 · {table.SlotCount * 8} 字节";

    private readonly Dictionary<uint, Dictionary<uint, ClientFunctionAnnotation[]>> nearbyReferences = [];
    private ClientFunctionIndex? nearbyIndex;
    private ClientFunctionEntry? pendingNearbyEntry;
    private CancellationTokenSource? nearbyRequest;
    private void CodeHoverMoved(object sender, MouseEventArgs e)
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed || AssemblySyntaxText.IsLocationLink(e.OriginalSource) ||
            ReferenceEquals(sender, AssemblyRows) && AssemblyBranches.IsPointerOverBranch)
        {
            EndPointerHover();
            return;
        }
        if (pendingNearbyEntry is { } pending &&
            (e.OriginalSource is not Run { Tag: ClientInstructionTokenKind.Number, Parent: AssemblySyntaxText { DataContext: AssemblyRow underPointer } } ||
             underPointer.Instruction.Rva < pending.Rva || underPointer.Instruction.Rva >= pending.EndRva))
            CancelNearbyReferences();
        var view = (FrameworkElement)sender;
        if (!ShowCodeHelpUnderPointer(view, e.OriginalSource)) UpdateCodeHover(view, e.OriginalSource);
        if (ReferenceEquals(view, AssemblyRows)) UpdateAssemblyPointerRanges(e.OriginalSource);
        else if (ReferenceEquals(view, ImageStickyFunctionName))
            SetStickyFunctionHover(e.OriginalSource is Run run && AssemblyHasSemanticHelp(ImageStickyFunctionName, run) ? run : null);
    }

    private void UpdateCodeHover(FrameworkElement view, object? target)
    {
        if (view is CppCodeEditor editor && TokenAt(editor, Mouse.GetPosition(editor.TextArea.TextView)) is { } token &&
            CppGameReference(token) is { } cppReference)
        {
            ShowInstructionHover(view, editor.TextArea.TextView, CppHoverBounds(editor, token), cppReference);
            if (instructionHover != null) SetCppPointerRange(editor, token);
            else ClearCodePointerRanges();
            return;
        }
        if (target is Run { Parent: AssemblySyntaxText cell } run && AssemblyGameReferences(run) is { Length: > 0 } matches)
        {
            ShowAssemblyGameHover(view, cell, AssemblyHoverBounds(cell, run), matches);
            return;
        }
        CloseInstructionTooltip();
        if (!ReferenceEquals(view, AssemblyRows)) ClearCodePointerRanges();
    }

    private void ShowInstructionHover(FrameworkElement view, FrameworkElement anchor, Rect bounds, ClientFunctionAnnotation match)
    {
        if (bounds.IsEmpty || !IsCardReference(match.Kind)) { CloseInstructionTooltip(); return; }
        var key = new InstructionCardKey(match.Kind, match.Id);
        if (instructionHover is { Group: null } current && current.Key == key && current.Owner == view && current.Rva == match.Rva &&
            current.ToolTip.PlacementTarget == anchor && current.ToolTip.PlacementRectangle == bounds) return;
        CloseInstructionTooltip();
        CloseDefaultAssemblyTip();
        instructionHover = new(view, match.Rva, key, CreateCodeHover(anchor, bounds));
        StartInstructionCard(instructionHover);
    }

    private void ShowAssemblyGameHover(FrameworkElement view, FrameworkElement anchor, Rect bounds, ClientFunctionAnnotation[] matches)
    {
        if (matches.Length == 1)
        {
            ShowInstructionHover(view, anchor, bounds, matches[0]);
            return;
        }
        if (bounds.IsEmpty) { CloseInstructionTooltip(); return; }
        if (instructionHover is { Group: { } group } current && current.Owner == view &&
            current.ToolTip.PlacementTarget == anchor && current.ToolTip.PlacementRectangle == bounds &&
            group.SequenceEqual(matches)) return;
        CloseInstructionTooltip();
        CloseDefaultAssemblyTip();
        var tip = CreateCodeHover(anchor, bounds);
        uint rva = matches[0].Rva;
        var labels = assemblyReferenceComments.GetValueOrDefault(rva);
        tip.Content = AssemblySyntaxText.ReferenceLabelCards(matches.Select(match =>
            new AssemblyRowReference(match.Kind, match.Id, labels?.FirstOrDefault(label =>
                label.Kind == match.Kind && label.Id == match.Id)?.Label)).ToArray());
        instructionHover = new(view, rva, default, tip, matches);
        tip.IsOpen = true;
    }

    private ToolTip CreateCodeHover(FrameworkElement anchor, Rect bounds) => new()
    {
        Style = (Style)FindResource("FunctionHoverToolTip"), PlacementTarget = anchor, Placement = PlacementMode.Top,
        PlacementRectangle = bounds, IsHitTestVisible = false
    };

    private static Rect CppHoverBounds(CppCodeEditor editor, CodeToken token)
    {
        var span = token.HoverSpan;
        return editor.GetCodeSpanBounds(token.Line, span.Start, span.Length);
    }

    private static Rect AssemblyHoverBounds(AssemblySyntaxText cell, Run run)
    {
        if (!cell.IsMeasureValid || !cell.IsArrangeValid) return Rect.Empty;
        try
        {
            var bounds = Rect.Union(run.ContentStart.GetCharacterRect(LogicalDirection.Forward),
                run.ContentEnd.GetCharacterRect(LogicalDirection.Backward));
            return Rect.Intersect(bounds, new Rect(cell.RenderSize));
        }
        catch (ArgumentException) { return Rect.Empty; }
    }

    private ToolTip? defaultAssemblyTip;

    private void CloseDefaultAssemblyTip()
    {
        if (defaultAssemblyTip != null) defaultAssemblyTip.IsOpen = false;
        defaultAssemblyTip = null;
    }

    private static bool IsMachineText(AssemblySyntaxText cell) =>
        cell.GetBindingExpression(AssemblySyntaxText.SegmentsProperty)?.ParentBinding.Path.Path == nameof(AssemblyRow.MachineTokens);

    private ClientFunctionAnnotation[] AssemblyGameReferences(object? target)
    {
        if (target is not Run { Tag: ClientInstructionTokenKind.Number, Parent: AssemblySyntaxText { DataContext: AssemblyRow row } cell } run ||
            !row.IsInstruction || IsAssemblyAnnotationRun(run) || cell.Segments is not { } segments) return [];
        int position = 0;
        for (var previous = run.PreviousInline; previous != null; previous = previous.PreviousInline) position++;
        if (position >= segments.Count) return [];
        uint rva = row.Instruction.Rva;
        var references = instructionReferences?.GetValueOrDefault(rva);
        if (references == null && (analysis == null || rva < analysis.Entry.Rva || rva >= analysis.Entry.EndRva))
            references = NearbyReferences(row);
        if (references == null) return [];
        IReadOnlyList<ClientInstructionToken> content = segments;
        int[] hits = [position];
        if (IsMachineText(cell))
        {
            if (row.DecimalInstruction is not { } instructionTokens) return [];
            content = instructionTokens;
            hits = ClientInstructionHighlightMap.Create(row.Instruction, content, segments).FromByte(position).ContentTokens;
        }
        return references.Where(reference => IsCardReference(reference.Kind) &&
                hits.Any(hit => AssemblySyntaxText.MatchesGameReference(content, hit, reference.OperandIndex, reference.Id)))
            .DistinctBy(reference => (reference.Kind, reference.Id)).ToArray();
    }

    private ClientFunctionAnnotation[]? NearbyReferences(AssemblyRow row)
    {
        if (stopped || Mouse.LeftButton == MouseButtonState.Pressed || index is not { CatalogMatched: true } current ||
            !ReferenceEquals(current, row.Index) ||
            current.FindFunction(row.Instruction.Rva) is not { } entry) return null;
        if (!ReferenceEquals(nearbyIndex, current))
        {
            nearbyReferences.Clear();
            nearbyIndex = current;
        }
        if (nearbyReferences.TryGetValue(entry.Rva, out var cached)) return cached.GetValueOrDefault(row.Instruction.Rva);
        if (pendingNearbyEntry?.Rva != entry.Rva)
        {
            CancelNearbyReferences();
            pendingNearbyEntry = entry;
            nearbyRequest = new CancellationTokenSource();
            Track(LoadNearbyReferencesAsync(current, source, entry, nearbyRequest));
        }
        return null;
    }

    private void CancelNearbyReferences()
    {
        nearbyRequest?.Cancel();
        nearbyRequest = null;
        pendingNearbyEntry = null;
    }

    private async Task LoadNearbyReferencesAsync(ClientFunctionIndex current, LocalGameSource? game, ClientFunctionEntry entry,
        CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(150, token);
            var results = await Task.Run(() =>
            {
                var fn = current.Disassemble(entry, token);
                return current.ReadInstructionReferences(fn, token).GroupBy(reference => reference.Rva)
                    .ToDictionary(group => group.Key, group => group.ToArray());
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(current, index) || !ReferenceEquals(game, source)) return;
            if (nearbyReferences.Count >= 12) nearbyReferences.Remove(nearbyReferences.Keys.First());
            nearbyReferences[entry.Rva] = results;
            if (AssemblyRows.IsMouseOver && Mouse.LeftButton != MouseButtonState.Pressed &&
                Mouse.DirectlyOver is Run { Parent: AssemblySyntaxText { DataContext: AssemblyRow hit } } run &&
                hit.Instruction.Rva >= entry.Rva && hit.Instruction.Rva < entry.EndRva &&
                AssemblyGameReferences(run) is { Length: > 0 } matches && run.Parent is AssemblySyntaxText cell)
                ShowAssemblyGameHover(AssemblyRows, cell, AssemblyHoverBounds(cell, run), matches);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            if (ReferenceEquals(nearbyRequest, request))
            {
                nearbyRequest = null;
                pendingNearbyEntry = null;
            }
            request.Dispose();
        }
    }

    internal static bool TryLiteral(string text, out uint value)
    {
        bool success = CodeNumberRadixMenu.TryParse(text, out ulong magnitude) && magnitude <= uint.MaxValue;
        value = success ? (uint)magnitude : 0;
        return success;
    }

    private void EndInstructionHover()
    {
        instructionHover = null;
        instructionCardRequest?.Cancel();
        instructionCardRequest = null;
    }

    private void StartInstructionCard(InstructionHover hover)
    {
        if (!hover.Owner.IsVisible || stopped || instructionCardRequest != null) return;
        if (instructionCardCache.TryGetValue(hover.Key, out var card))
        {
            ShowInstructionCard(hover, card);
            return;
        }

        instructionCardRequest = new CancellationTokenSource();
        Track(LoadInstructionCardAsync(hover, source, instructionCardRequest));
    }

    private async Task LoadInstructionCardAsync(InstructionHover hover, LocalGameSource? game, CancellationTokenSource request)
    {
        var token = request.Token;
        var baseline = referenceCardSource;
        var side = executablePath is { } path ? GameForExecutable(path) : null;
        try
        {
            await Task.Delay(90, token);
            var card = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!Enum.TryParse<GameActionDetailKind>(hover.Key.Kind, out var kind))
                {
                    string? label = ComparisonActionCards.ReadLabel(baseline,
                        hover.Key.Kind is "ActionParam" or "Permission" ? side ?? game : game, hover.Key.Kind, hover.Key.Id);
                    return new InstructionCard(null, null, label ?? "");
                }
                var provider = baseline ?? game;
                var detail = provider?.ReadActionDetail(kind, hover.Key.Id);
                if (detail == null && game != null && !ReferenceEquals(provider, game))
                {
                    provider = game;
                    detail = provider.ReadActionDetail(kind, hover.Key.Id);
                }
                if (detail == null || provider == null) return new InstructionCard(null, null);
                token.ThrowIfCancellationRequested();
                return new InstructionCard(detail, ActionDetailCard.ReadIcon(provider, detail.Icon),
                    UnlockJobIcon: detail.Level > 0 ? ActionDetailCard.ReadIcon(provider, detail.UnlockJobIcon) : null);
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(instructionHover, hover) ||
                !hover.Owner.IsVisible || !ReferenceEquals(source, game) || !ReferenceEquals(referenceCardSource, baseline))
                return;

            if (instructionCardCache.Count >= 384) instructionCardCache.Clear();
            instructionCardCache[hover.Key] = card;
            ShowInstructionCard(hover, card);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            if (ReferenceEquals(instructionCardRequest, request)) instructionCardRequest = null;
            request.Dispose();
        }
    }

    private void ShowInstructionCard(InstructionHover hover, InstructionCard? card)
    {
        if (card == null) return;
        var icon = card.Icon == null ? null : new Image { Source = card.Icon, Width = 40, Height = 40 };
        if (card.Detail is { } detail)
        {
            hover.ToolTip.Style = (Style)FindResource("InstructionCardToolTip");
            hover.ToolTip.Content = ActionDetailCard.Create(detail, icon, compact: true, keyLabel: $"#{hover.Key.Id}", unlockJobIcon: card.UnlockJobIcon);
        }
        else if (card.Label == null && Enum.TryParse<GameActionDetailKind>(hover.Key.Kind, out var kind))
        {
            hover.ToolTip.Style = (Style)FindResource("InstructionCardToolTip");
            hover.ToolTip.Content = ActionDetailCard.CreateMissing(kind, hover.Key.Id);
        }
        else
        {
            hover.ToolTip.Content = ReferenceLabelCard(hover.Key.Kind, hover.Key.Id, card.Label);
        }
        hover.ToolTip.IsOpen = true;
    }

    internal static StackPanel ReferenceLabelCard(string kind, uint id, string? label)
    {
        var body = new StackPanel { MaxWidth = 400 };
        body.Children.Add(new TextBlock { Text = $"{kind} #{id}", FontWeight = FontWeights.SemiBold });
        if (string.IsNullOrWhiteSpace(label))
            label = IsNavigableReference(kind) ? "当前数据源未提供此行。" : "当前符号资料未提供此编号的名称。";
        if (!string.IsNullOrWhiteSpace(label)) body.Children.Add(InstructionTipText(label, new Thickness(0, 4, 0, 0)));
        return body;
    }

    private static TextBlock InstructionTipText(string text, Thickness margin = default) =>
        new() { Text = text, Margin = margin, TextWrapping = TextWrapping.Wrap };
}
