using System.IO;
using System.Windows;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    internal readonly record struct CodeHistoryLocation(string Path, uint? Function, uint? Rva,
        long? FileOffset = null, bool? SectionHeader = null, string? Name = null);

    private const int CodeHistoryLimit = 80;
    private readonly List<CodeHistoryLocation> codeBack = [], codeForward = [];
    private bool restoringCodeHistory;
    internal event Func<CodeHistoryLocation, Task>? RestoreCodeHistoryRequested;

    internal void RememberCppCodeNavigation(string path, uint function, uint? anchor) =>
        RememberCodeNavigation(new(path, function, anchor));

    internal void RememberActiveCodeTab()
    {
        if (!restoringCodeHistory && CurrentCodeHistoryLocation() is { } previous) RememberCodeOrigin(previous);
    }

    internal void RememberAssemblyCodeNavigation(string path, uint? rva, long? offset, bool functionDeclaration)
    {
        if (rva.HasValue || offset.HasValue)
            RememberCodeNavigation(ImageHistoryLocation(path, new(rva, offset) { SectionHeader = functionDeclaration ? false : null }));
    }

    internal void OpenCodeAssemblyLocation(uint? rva, long? fileOffset, bool? sectionHeader = null)
    {
        if (!rva.HasValue && !fileOffset.HasValue) return;
        OpenImageLocation(new(rva, fileOffset)
        {
            SectionHeader = sectionHeader,
            Alignment = sectionHeader.HasValue ? ImageAlignment.Header : ImageAlignment.UpperViewport
        }, remember: false);
    }

    private static CodeHistoryLocation ImageHistoryLocation(string path, ImageLocation image) =>
        new(path, null, image.Rva, image.Rva.HasValue ? null : image.Offset, image.SectionHeader);

    private CodeHistoryLocation? CurrentCodeHistoryLocation()
    {
        if (executablePath is not { } path) return null;
        if (currentPage == "cpp")
        {
            if (CurrentCppNavigation() is not { } cpp) return null;
            string? name = LocalSymbolName(cpp.Function) ?? FindDirectoryEntry(cpp.Function)?.Name;
            return new(path, cpp.Function, cpp.Instruction, Name: name);
        }
        return SelectedImageLocation() is { } image ? ImageHistoryLocation(path, image) : null;
    }

    private static bool SameCodeLocation(CodeHistoryLocation first, CodeHistoryLocation second) =>
        string.Equals(first.Path, second.Path, StringComparison.OrdinalIgnoreCase) &&
        first.Function == second.Function && first.Rva == second.Rva &&
        first.FileOffset == second.FileOffset && first.SectionHeader == second.SectionHeader;

    private void RememberCodeNavigation(CodeHistoryLocation next) =>
        RememberCodeNavigation(CurrentCodeHistoryLocation(), next);

    private void RememberCodeNavigation(CodeHistoryLocation? origin, CodeHistoryLocation next)
    {
        if (restoringCodeHistory || origin is not { } previous || SameCodeLocation(previous, next)) return;
        RememberCodeOrigin(previous);
    }

    private void RememberCodeOrigin(CodeHistoryLocation previous)
    {
        PushCodeHistory(codeBack, previous);
        codeForward.Clear();
        UpdateCodeHistoryButtons();
    }

    private static void PushCodeHistory(List<CodeHistoryLocation> stack, CodeHistoryLocation location)
    {
        if (stack.Count > 0 && SameCodeLocation(stack[^1], location)) return;
        if (stack.Count == CodeHistoryLimit) stack.RemoveAt(0);
        stack.Add(location);
    }

    private void ResetCodeHistory()
    {
        codeBack.Clear();
        codeForward.Clear();
        UpdateCodeHistoryButtons();
    }

    private void UpdateCodeHistoryButtons()
    {
        ImageBackButton.IsEnabled = !restoringCodeHistory && codeBack.Count > 0;
        ImageForwardButton.IsEnabled = !restoringCodeHistory && codeForward.Count > 0;
    }

    private async void NavigateCodeBack(object sender, RoutedEventArgs e) =>
        await MoveCodeHistoryAsync(codeBack, codeForward);

    private async void NavigateCodeForward(object sender, RoutedEventArgs e) =>
        await MoveCodeHistoryAsync(codeForward, codeBack);

    private async Task MoveCodeHistoryAsync(List<CodeHistoryLocation> from, List<CodeHistoryLocation> to)
    {
        if (restoringCodeHistory || from.Count == 0) return;
        var previous = CurrentCodeHistoryLocation();
        CodeHistoryLocation target;
        do
        {
            target = from[^1];
            from.RemoveAt(from.Count - 1);
        }
        while (from.Count > 0 && previous is { } same && SameCodeLocation(same, target));

        if (previous is { } current && SameCodeLocation(current, target))
        {
            UpdateCodeHistoryButtons();
            return;
        }
        restoringCodeHistory = true;
        UpdateCodeHistoryButtons();
        try
        {
            if (RestoreCodeHistoryRequested is { } restore) await restore(target);
            else if (target.Function is uint function) OpenCppDocument(function, target.Rva);
            else OpenCodeAssemblyLocation(target.Rva, target.FileOffset, target.SectionHeader);
            if (previous.HasValue) PushCodeHistory(to, previous.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MainWindow.Notify(this, "无法恢复代码位置 · " + ex.Message);
        }
        finally
        {
            restoringCodeHistory = false;
            UpdateCodeHistoryButtons();
        }
    }
}
