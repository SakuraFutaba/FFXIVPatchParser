using System.IO;
using System.Windows;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private Task? indexLoad;
    private Task? analysisLoad;

    private LocalGameSource? GameForExecutable(string path)
    {
        bool Matches(LocalGameSource? game) => game != null && string.Equals(path,
            Path.Combine(Path.GetDirectoryName(game.SqPackPath)!, "ffxiv_dx11.exe"), StringComparison.OrdinalIgnoreCase);
        return Matches(source) ? source : Matches(referenceCardSource) ? referenceCardSource : null;
    }

    private bool AtPatchExecutable(string path) => IsVisible && !stopped &&
        string.Equals(executablePath, path, StringComparison.OrdinalIgnoreCase);

    private async Task<ClientFunctionIndex?> ReadPatchIndexAsync(string path)
    {
        EnsureIndex();
        if (index == null && indexLoad is { } pending) await pending;
        return AtPatchExecutable(path) ? index : null;
    }

    internal async Task<(uint Rva, string Name)?> ReadPatchCodeTargetAsync(string path, uint rva)
    {
        if (await ReadPatchIndexAsync(path) is not { } current || !current.IsExecutableRva(rva)) return null;
        uint entry = current.FindFunction(rva)?.Rva ?? rva;
        return (entry, LocalSymbolName(entry) ?? current.FindVerifiedSymbolName(entry) ?? $"sub_{entry:X}");
    }

    internal async Task RunPatchCodeActionAsync(string path, uint rva, PatchCodeAction action)
    {
        if (await ReadPatchIndexAsync(path) is not { } current) return;
        switch (action)
        {
            case PatchCodeAction.References: ShowAddressReferences(rva); return;
            case PatchCodeAction.GoToAddress: OpenAddressJump(); return;
            case PatchCodeAction.SearchSignature: ShowExeSearch(ExeSearchKind.Signature); return;
            case PatchCodeAction.SearchText: ShowExeSearch(ExeSearchKind.Text); return;
            case PatchCodeAction.SearchValue: ShowExeSearch(ExeSearchKind.Value); return;
        }

        uint entry = current.FindFunction(rva)?.Rva ?? rva;
        if (!current.IsExecutableRva(entry)) return;
        if (analysis?.Entry.Rva != entry)
        {
            var choice = FindDirectoryEntry(entry);
            StartAnalysis(choice, entry, manual: choice?.Entry == null);
            if (analysisLoad is { } pending) await pending;
        }
        if (!AtPatchExecutable(path) || !ReferenceEquals(index, current) || analysis?.Entry.Rva != entry) return;
        var args = new RoutedEventArgs();
        switch (action)
        {
            case PatchCodeAction.Calls: OpenImageCalls(ExeActions, args); break;
            case PatchCodeAction.Evidence: OpenImageEvidence(ImageEvidenceButton, args); break;
            case PatchCodeAction.Branches: OpenImageFlow(ExeActions, args); break;
        }
    }
}
