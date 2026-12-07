using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

internal enum PatchCodeAction
{
    Assembly, Cpp, References, Calls, Evidence, Branches, GoToAddress, SearchSignature, SearchText, SearchValue
}

public partial class PatchFunctionDiffView
{
    private sealed record DirectoryEntry(ClientFunctionPair Pair, string Name);

    private FunctionCommentStore? beforeNotes, afterNotes;
    private IReadOnlyDictionary<uint, string> beforeAliases = new Dictionary<uint, string>();
    private IReadOnlyDictionary<uint, string> afterAliases = new Dictionary<uint, string>();

    private ClientFunctionPair? SelectedDirectoryPair => (FunctionList.SelectedItem as DirectoryEntry)?.Pair;

    private DirectoryEntry? DirectoryEntryFor(ClientFunctionPair pair) =>
        FunctionList.Items.OfType<DirectoryEntry>().FirstOrDefault(entry => entry.Pair == pair);

    internal event Func<string, uint, PatchCodeAction, Task>? OpenCodeRequested;

    private async void OpenWorkspaceCode(bool before, uint rva, PatchCodeAction action)
    {
        if ((before ? beforePath : afterPath) is not { } input || OpenCodeRequested is not { } open) return;
        await open(input.Path, rva, action);
    }

    private FunctionCommentStore? SharedNotes(bool before) => before ? beforeNotes : afterNotes;

    private IReadOnlyDictionary<uint, string> SymbolAliases(bool before) => before ? beforeAliases : afterAliases;

    private void ResetSharedNotes()
    {
        beforeNotes = afterNotes = null;
        UpdateSymbolAliases();
    }

    private void LoadSharedNotes()
    {
        beforeNotes = Open(beforeIndex);
        afterNotes = beforeIndex?.Sha256 == afterIndex?.Sha256 ? beforeNotes : Open(afterIndex);
        UpdateSymbolAliases();

        FunctionCommentStore? Open(ClientFunctionIndex? index)
        {
            if (index == null) return null;
            try { return FunctionCommentStore.OpenDefault(index.Sha256); }
            catch (Exception error) when (ExeFunctionResearchView.IsCommentFileError(error))
            {
                MainWindow.Notify(this, "读取函数注释失败：" + error.Message);
                return null;
            }
        }
    }

    private void UpdateSymbolAliases()
    {
        beforeAliases = beforeNotes?.GetSymbols() ?? [];
        afterAliases = ReferenceEquals(beforeNotes, afterNotes) ? beforeAliases : afterNotes?.GetSymbols() ?? [];
    }

    private void RefreshSharedNotes()
    {
        try
        {
            bool changed = beforeNotes?.Reload() == true;
            if (!ReferenceEquals(beforeNotes, afterNotes)) changed |= afterNotes?.Reload() == true;
            if (!changed) return;
            UpdateSymbolAliases();
            ApplyFilter(reloadPreview: true);
        }
        catch (Exception error) when (ExeFunctionResearchView.IsCommentFileError(error))
        {
            MainWindow.Notify(this, "读取函数注释失败：" + error.Message);
        }
    }

    private string? AliasName(ClientFunctionPair pair, bool before) =>
        (before ? pair.BeforeRva : pair.AfterRva) is uint rva ? SymbolAliases(before).GetValueOrDefault(rva) : null;

    internal string PairDisplayName(ClientFunctionPair pair) => AliasName(pair, false) ?? AliasName(pair, true) ?? pair.Name;

    private bool RequestSymbolRename(bool before, uint rva)
    {
        if ((before ? beforeIndex : afterIndex) is not { } index || !index.IsExecutableRva(rva) ||
            SharedNotes(before) is not { } store) return false;
        string originalName = index.FindVerifiedSymbolName(rva) ?? index.FindFunction(rva)?.Name ?? $"sub_{rva:X}";
        if (!ExeFunctionResearchView.EditFunctionComment(this, store, FunctionCommentAnchor.Symbol(rva),
            $"{(before ? "旧版" : "新版")} · RVA 0x{rva:X}", rename: true, defaultText: originalName)) return false;
        UpdateSymbolAliases();
        ApplyFilter(reloadPreview: true);
        return true;
    }

    private void FunctionDirectoryMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(FunctionList, hit) is not ListBoxItem { DataContext: DirectoryEntry row } item) return;
        var pair = row.Pair;
        var menu = new ContextMenu { PlacementTarget = item, Placement = PlacementMode.MousePoint };
        menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制函数名", row.Name));
        if (row.Name != pair.Name) menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制原始函数名", pair.Name));
        menu.Items.Add(new Separator());
        AddSide(before: true, pair.BeforeRva);
        AddSide(before: false, pair.AfterRva);
        menu.IsOpen = true;
        e.Handled = true;

        void AddSide(bool before, uint? address)
        {
            if (address is not uint rva) return;
            var group = new MenuItem { Header = before ? "旧版" : "新版" };
            group.Items.Add(PathTreeView.CopyMenuItem(this, "复制 RVA", $"0x{rva:X}"));
            if (AliasName(pair, before) is { } alias && alias != row.Name)
                group.Items.Add(PathTreeView.CopyMenuItem(this, "复制此版本函数名", alias));
            var rename = new MenuItem { Header = "重命名函数…", InputGestureText = "N" };
            rename.Click += (_, _) => RequestSymbolRename(before, rva);
            group.Items.Add(rename);
            Add("在 SqPack 代码中打开 C++", PatchCodeAction.Cpp);
            Add("在 SqPack 代码中打开汇编", PatchCodeAction.Assembly);
            Add("查看引用", PatchCodeAction.References);
            Add("调用关系", PatchCodeAction.Calls);
            Add("定位证据", PatchCodeAction.Evidence);
            Add("分支图", PatchCodeAction.Branches);
            menu.Items.Add(group);

            void Add(string label, PatchCodeAction action)
            {
                var command = new MenuItem { Header = label };
                command.Click += (_, _) => OpenWorkspaceCode(before, rva, action);
                group.Items.Add(command);
            }
        }
    }

    private void FunctionDirectoryKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || SelectedDirectoryPair is not { } pair ||
            (pair.AfterRva ?? pair.BeforeRva) is not uint rva) return;
        bool before = pair.AfterRva == null;
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        switch (key)
        {
            case Key.N: RequestSymbolRename(before, rva); break;
            case Key.F12:
            case Key.X: OpenWorkspaceCode(before, rva, PatchCodeAction.References); break;
            case Key.G: OpenWorkspaceCode(before, rva, PatchCodeAction.GoToAddress); break;
            default: return;
        }
        e.Handled = true;
    }
}
