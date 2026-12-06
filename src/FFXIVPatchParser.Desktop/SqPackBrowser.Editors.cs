using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    internal enum EditorGroup { Textures, Uld, Models, Character, Audio, Maps, NativeTables, Research, PatchImages, PatchModels, PatchAudio, Files, GameFiles, Code }

    private readonly Dictionary<EditorGroup, WorkspaceEditorTabs> editors = [];
    internal event Action? EditorTabsChanged;
    internal event Action<WorkspaceEditorDocument>? EditorDocumentOpened;
    internal event Action<EditorGroup, ClosedWorkspaceEditor>? EditorClosed;

    private EditorGroup? CurrentEditorGroup => currentPage switch
    {
        SqPackPage.Tables when IsResearchTableMode => EditorGroup.Research,
        SqPackPage.Images when imagePage == ImagePage.Textures => EditorGroup.Textures,
        SqPackPage.Images when imagePage == ImagePage.Uld => EditorGroup.Uld,
        SqPackPage.Models => showCharacterPreview ? EditorGroup.Character : EditorGroup.Models,
        SqPackPage.Audio => EditorGroup.Audio,
        SqPackPage.Maps => EditorGroup.Maps,
        SqPackPage.PatchImages => EditorGroup.PatchImages,
        SqPackPage.PatchModels => EditorGroup.PatchModels,
        SqPackPage.PatchAudio => EditorGroup.PatchAudio,
        SqPackPage.Code => EditorGroup.Code,
        SqPackPage.Files => showGameDirectory ? EditorGroup.GameFiles : EditorGroup.Files,
        _ => null
    };

    internal bool HasResearchEditorTabs => editors[EditorGroup.Research].HasDocuments;

    internal void RenderEditorTabs(Panel panel, bool startsAtEditorEdge = true, Action? showResearch = null)
    {
        if (currentPage == SqPackPage.Tables)
            editors[EditorGroup.Research].Render(panel, startsAtEditorEdge, IsResearchTableMode ? null : showResearch);
        else if (CurrentEditorGroup is { } group && editors.TryGetValue(group, out var tabs)) tabs.Render(panel, startsAtEditorEdge);
        else panel.Children.Clear();
    }

    internal Task CloseCurrentEditorAsync()
    {
        if (CurrentEditorGroup is { } group) return editors[group].CloseCurrentAsync();
        return currentPage == SqPackPage.Tables && selectedTable is { } name ? CloseLocalTableTab(name) : Task.CompletedTask;
    }

    internal void PinFileEditor() => editors[EditorGroup.Files].PinCurrent();
    internal static string EditorFileName(string path) => path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];

    private void InitializeEditors()
    {
        WorkspaceEditorTabs Group(EditorGroup group, Action empty, TreeView? tree = null, bool single = false)
        {
            var tabs = new WorkspaceEditorTabs(group.ToString(), () =>
            {
                if (tree != null) PathTreeView.ClearSelection(tree);
                empty();
            }, single);
            tabs.Changed += () =>
            {
                if (CurrentEditorGroup == group || (group == EditorGroup.Research && currentPage == SqPackPage.Tables))
                    EditorTabsChanged?.Invoke();
            };
            tabs.Opened += document => EditorDocumentOpened?.Invoke(document);
            tabs.Closed += closed => EditorClosed?.Invoke(group, closed);
            if (tree != null) tabs.BindPin(tree, element =>
                FindAncestor<TreeViewItem>(element)?.DataContext is IPathTreeRow { IsDirectory: false });
            return editors[group] = tabs;
        }

        var textures = Group(EditorGroup.Textures, () =>
        {
            CurrentTexturePath = null;
            TexturePath.Clear();
            LocalTexturePreview.SetImage(null);
            IconsList.SelectedIndex = -1;
        }, TextureTree);
        textures.BindPin(IconsList, element => FindAncestor<ListBoxItem>(element) != null);
        Group(EditorGroup.PatchImages, () => { PatchImagePath.Clear(); PatchTexturePreview.SetImage(null); }, PatchImagesList);
        Group(EditorGroup.PatchModels, PatchModelPreview.CloseEditor, PatchModelsList);
        Group(EditorGroup.PatchAudio, PatchAudioPreview.CloseEditor, PatchAudioList);
        LocalModelsPanel.Editors = Group(EditorGroup.Models, LocalModelsPanel.CloseEditor, LocalModelsPanel.ModelTree);
        LocalCharacterPanel.Editors = Group(EditorGroup.Character, LocalCharacterPanel.CloseEditor, single: true);
        LocalAudioPanel.Editors = Group(EditorGroup.Audio, LocalAudioPanel.CloseEditor, LocalAudioPanel.AudioTree);
        LocalMapsPanel.Editors = Group(EditorGroup.Maps, LocalMapsPanel.CloseEditor);
        LocalMapsPanel.Editors.BindPin(LocalMapsPanel.MapList, e => FindAncestor<DataGridRow>(e) != null);
        ResearchTablesPanel.Editors = Group(EditorGroup.Research, ResearchTablesPanel.CloseEditor);
        ResearchTablesPanel.Editors.BindPin(ResearchTablesPanel.TableChoices, e => FindAncestor<ListBoxItem>(e) != null);
        LocalUldBrowser.Editors = Group(EditorGroup.Uld, LocalUldBrowser.CloseEditor);
        LocalUldBrowser.Editors.BindPin(LocalUldBrowser.UldDirectoryList, e => FindAncestor<ListBoxItem>(e) != null);
        Group(EditorGroup.Files, () => { CancelFilePreview(); FileTree.ClearSelection(); ResetFilePreview(); FileEditorCleared?.Invoke(); }, FileTree.DirectoryTree);
        Group(EditorGroup.Code, () =>
        {
            physicalFile = null;
            showExecutableDiff = false;
            LocalExecutableDiff.CancelWork();
            ClearGameFilePreview();
            GameFilePath.Text = "选择代码条目查看详情。";
        });
        Group(EditorGroup.GameFiles, () =>
        {
            PathTreeView.ClearSelection(GameFileResults);
            physicalFile = null;
            showExecutableDiff = false;
            LocalExecutableDiff.CancelWork();
            ClearGameFilePreview();
            GameFilePath.Text = "选择文件查看字节。";
            GameFileBytes.Clear(); GameFileOffset.Clear();
            GameFilePrevious.IsEnabled = GameFileNext.IsEnabled = false;
        }, GameFileTree).BindPin(GameFileResults, element =>
            FindAncestor<TreeViewItem>(element)?.DataContext is PathTreeNode { Payload: System.IO.FileInfo });
    }

    private int editorSourceVersion;

    private void ClearEditorGroups(bool patchOnly)
    {
        if (!patchOnly) editorSourceVersion++;
        foreach (var (group, tabs) in editors)
            if (!patchOnly || group is EditorGroup.PatchImages or EditorGroup.PatchModels or EditorGroup.PatchAudio)
                tabs.Reset();
    }
}
