using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Documents;
using System.Globalization;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record InstructionHover(FrameworkElement Owner, uint Rva, InstructionCardKey Key, ToolTip ToolTip);
    private sealed record InstructionCard(GameActionDetail? Detail, BitmapSource? Icon, string? Label = null);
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
        if (!hoverEventsAttached)
        {
            hoverEventsAttached = true;
            foreach (FrameworkElement element in new FrameworkElement[] { AssemblyRows, CppEditor })
            {
                element.MouseMove += CodeHoverMoved;
                element.MouseLeave += (_, _) => CloseInstructionTooltip();
                element.IsVisibleChanged += (_, e) => { if (e.NewValue is false) CloseInstructionTooltip(); };
                element.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => CloseInstructionTooltip()));
            }
            CppEditor.PreviewMouseLeftButtonDown += CppTableLinkClicked;
        }
        if (!current.CatalogMatched || source is not { } game || stopped) return;
        instructionReferenceRequest = new CancellationTokenSource();
        Track(LoadInstructionReferencesAsync(current, active, game, instructionReferenceRequest));
    }

    private async Task LoadInstructionReferencesAsync(ClientFunctionIndex current, ClientFunctionAnalysis active,
        LocalGameSource game, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var references = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!string.Equals(game.GameVersion, current.Build, StringComparison.Ordinal)) return null;
                return current.ReadInstructionReferences(active, token)
                    .GroupBy(reference => reference.Rva)
                    .ToDictionary(group => group.Key, group => group.ToArray());
            }, token);
            if (!token.IsCancellationRequested && ReferenceEquals(index, current) && ReferenceEquals(game, source))
            {
                instructionReferences = references;
                foreach (var view in new FrameworkElement[] { AssemblyRows, CppEditor })
                    if (view.IsMouseOver && !ShowCodeHelpUnderPointer(view, Mouse.DirectlyOver)) UpdateCodeHover(view, Mouse.DirectlyOver);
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

    private void ResetInstructionTooltips()
    {
        instructionReferenceRequest?.Cancel();
        instructionReferenceRequest = null;
        instructionReferences = null;
        CloseInstructionTooltip();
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
        if (sender is not DataGridRow { DataContext: AssemblyRow row } owner) return;
        if (instructionHover != null || codeHelpHover != null || AssemblyBranches.IsPointerOverBranch) { e.Handled = true; return; }
        var tooltip = owner.ToolTip as ToolTip ?? new ToolTip { Placement = PlacementMode.MousePoint };
        owner.ToolTip = tooltip;
        var body = new StackPanel { MaxWidth = 466 };
        var tokens = AssemblyNumberFormatIndex == 1 ? row.DecimalInstruction : row.HexInstruction;
        var text = tokens == null ? row.Instruction.Text : string.Concat(tokens.Select(token => token.Text));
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

    private bool hoverEventsAttached;
    private void CodeHoverMoved(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, AssemblyRows) && AssemblyBranches.IsPointerOverBranch &&
            e.OriginalSource is DependencyObject target &&
            ItemsControl.ContainerFromElement(AssemblyRows, target) is DataGridRow { ToolTip: ToolTip tip })
            tip.IsOpen = false;
        var view = (FrameworkElement)sender;
        if (!ShowCodeHelpUnderPointer(view, e.OriginalSource)) UpdateCodeHover(view, e.OriginalSource);
    }

    private void UpdateCodeHover(FrameworkElement view, object? target)
    {
        if (instructionReferences is not { } lookup) return;
        IEnumerable<uint> addresses;
        uint id;
        ClientFunctionAnnotation? match = null, fallback = null;
        if (view is CppCodeEditor editor && TokenAt(editor, Mouse.GetPosition(editor.TextArea.TextView)) is { } token &&
            token.TryReadId(out id) && cppDocument is { } doc && token.Line < doc.Lines.Count)
        {
            int line = token.Line;
            addresses = doc.GameIdRvasByLine.TryGetValue(line, out var references)
                ? doc.Lines[line].Rvas.Concat(references)
                : doc.Lines[line].Rvas;
            if (FindCppReference(token, doc.IsReviewed && HasActionOnlyParameter) is { } typed)
                fallback = new(doc.Lines[line].Rvas.FirstOrDefault(), typed.Kind, typed.Id);
            if (!addresses.Any(rva => lookup.TryGetValue(rva, out var refs) && refs.Any(r => r.Id == id)))
                addresses = lookup.Keys.Where(rva => doc.LinkedLines.TryGetValue(rva, out int linked) && linked == line);
        }
        else if (target is Run { Tag: ClientInstructionTokenKind.Number, Parent: AssemblySyntaxText { DataContext: AssemblyRow row } asmCell } run &&
            asmCell.GetBindingExpression(AssemblySyntaxText.SegmentsProperty)?.ParentBinding.Path.Path != nameof(AssemblyRow.MachineTokens) &&
            TryLiteral(run.Text, out id))
        {
            addresses = [row.Instruction.Rva];
        }
        else { CloseInstructionTooltip(); return; }

        foreach (uint address in addresses)
            if (lookup.TryGetValue(address, out var refs))
                foreach (var reference in refs.Where(r => r.Id == id))
                {
                    if (match != null && match.Kind != reference.Kind) { CloseInstructionTooltip(); return; }
                    match = reference;
                }
        match ??= fallback;
        if (match == null || !IsNavigableReference(match.Kind) && match.Kind != "AgentId") { CloseInstructionTooltip(); return; }
        var key = new InstructionCardKey(match.Kind, id);
        if (instructionHover is { } current && current.Key == key && current.Owner == view && current.Rva == match.Rva) return;
        CloseInstructionTooltip();
        if (target is Run { Parent: AssemblySyntaxText cell } && ItemsControl.ContainerFromElement(AssemblyRows, cell) is DataGridRow {ToolTip: ToolTip rowTip})
            rowTip.IsOpen = false;
        var tip = new ToolTip
        {
            Style = (Style)FindResource("InstructionCardToolTip"),
            PlacementTarget = view,
            Placement = PlacementMode.MousePoint,
            IsHitTestVisible = false
        };
        instructionHover = new(view, match.Rva, key, tip);
        StartInstructionCard(instructionHover);
    }

    internal static bool TryLiteral(string text, out uint value)
    {
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex ? text.AsSpan(2) : text.AsSpan(), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out value);
    }

    private void EndInstructionHover()
    {
        instructionHover = null;
        instructionCardRequest?.Cancel();
        instructionCardRequest = null;
    }

    private void StartInstructionCard(InstructionHover hover)
    {
        if (!hover.Owner.IsVisible || source is not { } game || stopped || instructionCardRequest != null) return;
        if (instructionCardCache.TryGetValue(hover.Key, out var card))
        {
            ShowInstructionCard(hover, card);
            return;
        }

        instructionCardRequest = new CancellationTokenSource();
        Track(LoadInstructionCardAsync(hover, game, instructionCardRequest));
    }

    private async Task LoadInstructionCardAsync(InstructionHover hover, LocalGameSource game, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(90, token);
            var card = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!Enum.TryParse<GameActionDetailKind>(hover.Key.Kind, out var kind))
                    return game.ReadFunctionReferenceLabel(hover.Key.Kind, hover.Key.Id) is { } label
                        ? new InstructionCard(null, null, label) : null;
                var detail = game.ReadActionDetail(kind, hover.Key.Id);
                if (detail == null) return null;
                token.ThrowIfCancellationRequested();
                var texture = detail.Icon > 0 ? game.ReadCreatorIcon(detail.Icon) : null;
                var icon = texture == null ? null : SqPackBrowser.CreateBitmap(texture);
                return new InstructionCard(detail, icon);
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(instructionHover, hover) ||
                !hover.Owner.IsVisible || !ReferenceEquals(source, game))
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

    private static void ShowInstructionCard(InstructionHover hover, InstructionCard? card)
    {
        if (card == null) return;
        var icon = card.Icon == null ? null : new Image { Source = card.Icon, Width = 40, Height = 40 };
        if (card.Detail is { } detail)
            hover.ToolTip.Content = ActionDetailCard.Create(detail, icon, compact: true, keyLabel: $"#{hover.Key.Id}");
        else
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = $"{hover.Key.Kind} #{hover.Key.Id}", FontWeight = FontWeights.SemiBold });
            body.Children.Add(InstructionTipText(card.Label ?? "", new Thickness(0, 4, 0, 0)));
            var panel = new Border { Child = body, Padding = new Thickness(10), CornerRadius = new CornerRadius(6), MaxWidth = 420 };
            panel.SetResourceReference(Border.BackgroundProperty, "WorkspaceSurface");
            panel.SetResourceReference(TextElement.ForegroundProperty, "ShellText");
            hover.ToolTip.Content = panel;
        }
        hover.ToolTip.IsOpen = true;
    }

    private static TextBlock InstructionTipText(string text, Thickness margin = default) =>
        new() { Text = text, Margin = margin, TextWrapping = TextWrapping.Wrap };
}
