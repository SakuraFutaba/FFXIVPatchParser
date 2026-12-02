using System.Windows;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private void InitializeSignaturePanel()
    {
        SignatureDirectoryHost.Content = SignaturePanel.Directory;
        SignaturePanel.ResultChosen += ShowSignatureResult;
        SignaturePanel.OpenFunctionRequested += address => FollowAddress(address);
        SignaturePanel.OpenBytesRequested += (address, offset) => RequestBytes(address, offset);
    }

    private void SignatureSectionExpanded(object sender, RoutedEventArgs e) => UpdateSignaturePage();

    private void UpdateSignaturePage()
    {
        if (SignatureSection.IsExpanded) SignaturePanel.SetIndex(index);
        if (currentPage == "signatures")
        {
            SignaturePanel.Visibility = index == null ? Visibility.Collapsed : Visibility.Visible;
            FunctionHeading.Visibility = FunctionTabs.Visibility = Visibility.Collapsed;
        }
        else if (analysis != null)
        {
            FunctionHeading.Visibility = FunctionTabs.Visibility = Visibility.Visible;
        }
    }

    private void OpenSignatureResult(ClientSignatureResult result)
    {
        SignatureSection.IsExpanded = true;
        SignaturePanel.SetIndex(index);
        SignaturePanel.SelectResult(result);
        ShowSignatureResult();
    }

    private void ShowSignatureResult()
    {
        if (index == null) return;
        FunctionChosen?.Invoke();
        currentPage = "signatures";
        ShowPage();
    }

    private void LeaveSignaturePage()
    {
        if (currentPage == "signatures") SelectPage(AssemblyTab);
    }

    private static string BuildSignatureEvidence(ClientFunctionIndex current, uint rva)
    {
        if (current.FindSymbolNames(rva).Count == 0) return "";
        var matches = current.Signatures.Where(signature => signature.Status == "Resolved" &&
            signature.Kind == "Function" && signature.TargetRva == rva).ToArray();
        if (matches.Length == 0) return "";
        return string.Join(Environment.NewLine, new[] { "FFXIVClientStructs " + current.SignatureCommit }
            .Concat(matches.Select(signature => $"{signature.Name} · {signature.Source}:{signature.SourceLine}\n{signature.Evidence}\n{signature.Pattern}")));
    }
}
