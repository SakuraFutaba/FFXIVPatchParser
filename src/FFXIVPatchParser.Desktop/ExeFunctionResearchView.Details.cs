namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private const int CallerCacheLimit = 64;

    private readonly Dictionary<uint, IReadOnlyList<ClientFunctionCaller>> cachedCallers = [];
    private readonly Queue<uint> cachedCallerEntries = new();
    private CancellationTokenSource? callersRequest;
    private IReadOnlyList<ClientFunctionCaller>? currentCallers;

    private void StopFunctionDetails()
    {
        callersRequest?.Cancel();
    }

    private void ClearFunctionDetails()
    {
        StopFunctionDetails();
        callersRequest = null;
        currentCallers = null;
    }

    private void EnsureFunctionCallers(ClientFunctionAnalysis active)
    {
        if (index is not { } current || callersRequest != null) return;
        if (currentCallers == null && cachedCallers.TryGetValue(active.Entry.Rva, out var cached))
            currentCallers = cached;
        PopulateCallRows(active);
        if (currentCallers != null) return;
        callersRequest = new CancellationTokenSource();
        Track(ReadFunctionCallersAsync(current, active.Entry, callersRequest));
    }

    private async Task ReadFunctionCallersAsync(ClientFunctionIndex current, ClientFunctionEntry entry, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(80, token);
            var callers = await Task.Run(() => current.ReadFunctionCallers(entry, token), token);
            token.ThrowIfCancellationRequested();
            if (analysis is not { } active || !ReferenceEquals(active.Entry, entry)) return;
            currentCallers = callers;
            if (cachedCallers.TryAdd(entry.Rva, callers))
            {
                cachedCallerEntries.Enqueue(entry.Rva);
                if (cachedCallerEntries.Count > CallerCacheLimit)
                    cachedCallers.Remove(cachedCallerEntries.Dequeue());
            }
            if (CallsPage.IsVisible) PopulateCallRows(active);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) CallsSummary.Text = "无法读取直接调用点 · " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(callersRequest, request)) callersRequest = null;
            request.Dispose();
        }
    }

    private IEnumerable<ClientFunctionAnnotation> InstructionReferencesAt(IEnumerable<uint> addresses)
    {
        var references = instructionReferences;
        return references == null ? [] : addresses.SelectMany(address => references.GetValueOrDefault(address) ?? []);
    }

    private void PopulateGameDataMenu(System.Windows.Controls.MenuItem menu, IEnumerable<ClientFunctionAnnotation> entries)
    {
        menu.Items.Clear();
        foreach (var entry in entries.DistinctBy(reference => (reference.Kind, reference.Id)))
        {
            if (!Enum.TryParse<GameActionDetailKind>(entry.Kind, out var kind) || !Enum.IsDefined(kind)) continue;
            var card = instructionCardCache.GetValueOrDefault(new InstructionCardKey(entry.Kind, entry.Id));
            var caption = $"{kind} #{entry.Id}";
            var item = new System.Windows.Controls.MenuItem { Header = card?.Detail is not { } detail ? caption : $"{detail.Name} · {caption}" };
            item.Click += (_, _) => GameDataNavigateRequested?.Invoke(this, new(entry.Kind, entry.Id));
            menu.Items.Add(item);
        }
        menu.Visibility = menu.Items.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }
}
