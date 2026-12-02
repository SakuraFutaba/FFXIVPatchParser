using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record InstructionHover(DataGridRow Owner, AssemblyRow Row, ToolTip ToolTip, StackPanel Cards);
    private sealed record InstructionCard(GameActionDetail Detail, BitmapSource? Icon);
    private readonly record struct InstructionCardKey(GameActionDetailKind Kind, uint Id);

    private readonly Dictionary<InstructionCardKey, InstructionCard?> instructionCardCache = [];
    private LocalGameSource? instructionCardSource;
    private Dictionary<uint, ClientFunctionAnnotation[]>? instructionReferences;
    private CancellationTokenSource? instructionReferenceRequest;
    private CancellationTokenSource? instructionCardRequest;
    private InstructionHover? instructionHover;

    private void PrepareInstructionTooltips(ClientFunctionIndex current, ClientFunctionAnalysis active)
    {
        ResetInstructionTooltips();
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
                if (instructionHover is { } hover) StartInstructionCards(hover);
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
        var tip = instructionHover?.ToolTip;
        EndInstructionHover();
        if (tip != null) tip.IsOpen = false;
    }

    private void AssemblyInstructionToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not DataGridRow { DataContext: AssemblyRow row } owner) return;
        EndInstructionHover();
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

        var cards = new StackPanel();
        body.Children.Add(cards);
        tooltip.Content = body;
        instructionHover = new(owner, row, tooltip, cards);
        StartInstructionCards(instructionHover);
    }

    private void AssemblyInstructionToolTipClosing(object sender, ToolTipEventArgs e)
    {
        if (ReferenceEquals(sender, instructionHover?.Owner)) EndInstructionHover();
    }

    private void EndInstructionHover()
    {
        instructionHover = null;
        instructionCardRequest?.Cancel();
        instructionCardRequest = null;
    }

    private void StartInstructionCards(InstructionHover hover)
    {
        if (!ReferenceEquals(hover.Row, hover.Owner.DataContext) || !ReferenceEquals(hover.Row.Index, index) ||
            source is not { } game || stopped || instructionCardRequest != null ||
            instructionReferences is not { } lookup || !lookup.TryGetValue(hover.Row.Instruction.Rva, out var references))
            return;

        var entries = new List<(InstructionCardKey Key, string Evidence)>();
        foreach (var reference in references)
        {
            if (Enum.TryParse<GameActionDetailKind>(reference.Kind, out var kind) && Enum.IsDefined(kind))
                entries.Add((new(kind, reference.Id), reference.Evidence));
        }
        var missing = entries.Select(entry => entry.Key).Distinct().Where(key => !instructionCardCache.ContainsKey(key)).ToArray();
        if (missing.Length == 0)
        {
            ShowInstructionCards(hover.Cards, entries);
            return;
        }

        instructionCardRequest = new CancellationTokenSource();
        Track(LoadInstructionCardsAsync(hover, game, entries, missing, instructionCardRequest));
    }

    private async Task LoadInstructionCardsAsync(InstructionHover hover, LocalGameSource game,
        IReadOnlyList<(InstructionCardKey Key, string Evidence)> entries, InstructionCardKey[] missing,
        CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(90, token);
            var cards = await Task.Run(() => missing.Select(key =>
            {
                token.ThrowIfCancellationRequested();
                var detail = game.ReadActionDetail(key.Kind, key.Id);
                if (detail == null) return (key, Card: (InstructionCard?)null);
                token.ThrowIfCancellationRequested();
                var texture = detail.Icon > 0 ? game.ReadCreatorIcon(detail.Icon) : null;
                var icon = texture == null ? null : SqPackBrowser.CreateBitmap(texture);
                return (key, Card: new InstructionCard(detail, icon));
            }).ToArray(), token);
            if (token.IsCancellationRequested || !ReferenceEquals(instructionHover, hover) ||
                !ReferenceEquals(hover.Row, hover.Owner.DataContext) || !ReferenceEquals(source, game))
                return;

            if (instructionCardCache.Count + cards.Length > 384) instructionCardCache.Clear();
            foreach (var (key, card) in cards) instructionCardCache[key] = card;
            ShowInstructionCards(hover.Cards, entries);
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

    private void ShowInstructionCards(StackPanel panel, IEnumerable<(InstructionCardKey Key, string Evidence)> entries)
    {
        panel.Children.Clear();
        foreach (var (key, evidence) in entries)
        {
            if (!instructionCardCache.TryGetValue(key, out var card) || card == null) continue;
            var icon = card.Icon == null ? null : new Image { Source = card.Icon, Width = 40, Height = 40 };
            var view = ActionDetailCard.Create(card.Detail, icon, compact: true, keyLabel: $"#{key.Id}");
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(view);
            if (!string.IsNullOrWhiteSpace(evidence))
                panel.Children.Add(InstructionTipText(evidence, new Thickness(0, 3, 0, 0)));
        }
    }

    private static TextBlock InstructionTipText(string text, Thickness margin = default) =>
        new() { Text = text, Margin = margin, TextWrapping = TextWrapping.Wrap };
}
