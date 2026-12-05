using System.Windows;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private const double MinimumSignatureHeight = 112;
    private GridLength expandedSignatureHeight = new(199);

    private void InitializeSignaturePanel()
    {
        SignatureDirectoryHost.Content = SignaturePanel.Directory;
        SignaturePanel.ResultChosen += ShowSignatureResult;
        SignaturePanel.OpenFunctionRequested += address => FollowAddress(address);
        SignaturePanel.OpenBytesRequested += (address, offset) => RequestBytes(address, offset);
    }

    private void SignatureSectionExpanded(object sender, RoutedEventArgs e)
    {
        SignatureSectionSplitter.Visibility = Visibility.Visible;
        SignatureSectionRow.MinHeight = MinimumSignatureHeight;
        SignatureSectionRow.Height = expandedSignatureHeight;
        LimitSignatureHeight();
        UpdateSignaturePage();
    }

    private void SignatureSectionCollapsed(object sender, RoutedEventArgs e)
    {
        expandedSignatureHeight = SignatureSectionRow.Height;
        SignatureSectionRow.MinHeight = 0;
        SignatureSectionRow.Height = GridLength.Auto;
        SignatureSectionSplitter.Visibility = Visibility.Collapsed;
    }

    private void SignatureDirectorySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && SignatureSection?.IsExpanded == true) LimitSignatureHeight();
    }

    private void LimitSignatureHeight() => SignatureSectionRow.MaxHeight = Math.Max(MinimumSignatureHeight,
        FunctionDirectoryPane.ActualHeight - FunctionDirectoryPane.RowDefinitions[0].ActualHeight -
        FunctionDirectoryPane.RowDefinitions[1].MinHeight - SignatureSectionSplitter.Height);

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
