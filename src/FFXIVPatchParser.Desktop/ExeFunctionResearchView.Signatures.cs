using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private bool signatureBrowserActive;
    internal FrameworkElement SignatureDirectory => SignaturePanel.Directory;
    internal TextBox SignatureFilter => SignaturePanel.SearchBox;
    internal Panel SignatureFilterOptions => SignaturePanel.FilterOptions;
    internal bool HasSignatureFilterOptions => SignaturePanel.HasFilterOptions;
    internal event Action? SignatureChosen;
    internal QuickSearch QuickSignatures() => SignaturePanel.QuickSignatures();

    private void InitializeSignaturePanel()
    {
        SignatureDirectory.IsVisibleChanged += ViewVisibilityChanged;
        SignaturePanel.ResultChosen += ShowSignatureResult;
        SignaturePanel.FilterOptionsChanged += () => DirectoryOptionsChanged?.Invoke();
        SignaturePanel.OpenAddressRequested += (address, function) =>
        {
            if (executablePath != null || function) FollowAddress(address);
            else if (index?.TryMapRvaToFileOffset(address, out long offset) == true) RequestBytes(address, offset);
        };
    }

    internal void ShowSignatureBrowser(bool enabled)
    {
        signatureBrowserActive = enabled;
        if (!enabled) return;
        UpdateSignaturePage();
        EnsureIndex();
    }

    internal Action CaptureExecutablePage()
    {
        if (currentPage != "signatures") return CaptureImageView();
        var restore = SignaturePanel.CaptureView();
        return () =>
        {
            SignaturePanel.SetIndex(index);
            restore();
            SelectPage("signatures");
        };
    }

    private void UpdateSignaturePage()
    {
        if (signatureBrowserActive || currentPage == "signatures") SignaturePanel.SetIndex(index);
        if (currentPage == "signatures")
            SignaturePanel.Visibility = index == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenSignatureResult(ClientSignatureResult result)
    {
        SignaturePanel.SetIndex(index);
        SignaturePanel.SelectResult(result);
        ShowSignatureResult();
    }

    private void ShowSignatureResult()
    {
        if (index == null) return;
        SignatureChosen?.Invoke();
        currentPage = "signatures";
        ShowPage();
    }

    private void LeaveSignaturePage()
    {
        if (currentPage == "signatures") SelectPage("assembly");
    }

    private static string BuildSignatureEvidence(ClientFunctionIndex current, uint rva)
    {
        var matches = current.Signatures.Where(signature => signature.Status == "Resolved" &&
            signature.TargetRva == rva).ToArray();
        var lines = new List<string>();
        if (matches.Length > 0)
        {
            lines.Add("FFXIVClientStructs " + current.SignatureCommit);
            lines.AddRange(matches.Select(signature =>
                $"{signature.Name} · {signature.Source}:{signature.SourceLine}\n{signature.Evidence}\n{signature.Pattern}"));
        }
        lines.AddRange(current.FindTransferredSymbols(rva).Select(symbol =>
            $"{symbol.Name} · {symbol.Origin} · 来源 RVA {Hex(symbol.SourceRva)}\n{symbol.Evidence}"));
        if (current.FindSymbolLocation(rva) is { } location)
        {
            lines.AddRange(location.Patterns.Select(pattern => (pattern.RelativeOffset is int relative
                ? $"引用签名 · rel32 +{relative}, RIP +{pattern.NextOffset}\n" : "入口签名\n") + pattern.Pattern));
            if (location.References.Length > 0)
            {
                var addresses = location.References.Take(10).Select(reference => Hex(reference.SiteRva));
                lines.Add($"静态交叉引用 {location.References.Length:N0} 处\n{string.Join("、", addresses)}");
            }
        }
        return string.Join(Environment.NewLine, lines);
    }
}
