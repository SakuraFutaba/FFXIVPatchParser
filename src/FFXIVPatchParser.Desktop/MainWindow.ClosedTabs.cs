using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private sealed record ClosedTab(RadioButton Page, RadioButton? Mode, ClosedWorkspaceEditor Editor);
    private readonly List<ClosedTab> closedTabs = [];
    private bool reopeningTab;

    private void RememberClosedEditor(RadioButton page, RadioButton? mode, ClosedWorkspaceEditor closed)
    {
        closedTabs.RemoveAll(tab => tab.Page == page && string.Equals(tab.Editor.Key, closed.Key, StringComparison.OrdinalIgnoreCase));
        closedTabs.Add(new(page, mode, closed));
        if (closedTabs.Count > 30) closedTabs.RemoveAt(0);
    }

    private void RememberClosedSqPackEditor(SqPackBrowser.EditorGroup group, ClosedWorkspaceEditor closed)
    {
        var (page, mode) = group switch
        {
            SqPackBrowser.EditorGroup.Textures => (LocalImagesNav, TexturePageTab),
            SqPackBrowser.EditorGroup.Uld => (LocalImagesNav, UldPageTab),
            SqPackBrowser.EditorGroup.Models => (LocalModelsNav, ModelPageTabs.Children.OfType<RadioButton>()
                .FirstOrDefault(tab => tab.IsChecked == true && tab != CharacterPageTab) ?? ResourceModelTab),
            SqPackBrowser.EditorGroup.Character => (LocalModelsNav, CharacterPageTab),
            SqPackBrowser.EditorGroup.Audio => (LocalAudioNav, null),
            SqPackBrowser.EditorGroup.Maps => (LocalMapsNav, null),
            SqPackBrowser.EditorGroup.NativeTables => (SqPackNav, NativeTablePageTab),
            SqPackBrowser.EditorGroup.Research => (SqPackNav, ResearchTablePageTab),
            SqPackBrowser.EditorGroup.PatchImages => (PatchImagesNav, null),
            SqPackBrowser.EditorGroup.PatchModels => (PatchModelsNav, null),
            SqPackBrowser.EditorGroup.PatchAudio => (PatchAudioNav, null),
            SqPackBrowser.EditorGroup.Files => (LocalFilesNav, LocalAssetFilesTab),
            SqPackBrowser.EditorGroup.GameFiles => (LocalFilesNav, LocalGameFilesTab),
            SqPackBrowser.EditorGroup.Code => (LocalCodeNav, CodeTab(SelectedCodeMode)),
            _ => (null, null)
        };
        if (page != null) RememberClosedEditor(page, mode, closed);
    }

    private async Task ReopenLastClosedEditorAsync()
    {
        if (reopeningTab || restoringNavigation || operation != null || closedTabs.Count == 0) return;
        reopeningTab = true;
        try
        {
            await SqPackView.WaitForCurrentWorkAsync();
            if (operation != null) return;
            while (closedTabs.Count > 0)
            {
                var tab = closedTabs[^1];
                closedTabs.RemoveAt(closedTabs.Count - 1);
                if (!tab.Editor.CanReopen()) continue;
                WorkspaceInput.Dismiss(restoreFocus: true);
                tab.Page.IsChecked = true;
                if (tab.Mode != null) tab.Mode.IsChecked = true;
                await tab.Editor.ReopenAsync();
                break;
            }
        }
        catch (Exception ex) { SetStatus("无法重新打开标签 · " + ex.Message, true); }
        finally { reopeningTab = false; }
    }

    private void ForgetClosedEditors(bool patchSource)
    {
        var patchMedia = new[] { PatchImagesNav, PatchModelsNav, PatchAudioNav };
        closedTabs.RemoveAll(tab => patchMedia.Contains(tab.Page) || tab.Mode == PatchAssetsTab ||
            (patchSource ? tab.Page == PatchNav || tab.Page == DiffNav : tab.Page != PatchNav && tab.Page != DiffNav));
    }
}
