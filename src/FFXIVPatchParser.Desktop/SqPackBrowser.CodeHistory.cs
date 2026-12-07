using System.IO;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    private async Task RestoreCodeHistoryAsync(ExeFunctionResearchView.CodeHistoryLocation location)
    {
        var file = new FileInfo(location.Path);
        if (!file.Exists) throw new FileNotFoundException("找不到历史位置的客户端 EXE。", location.Path);
        openedExecutablePaths.Add(file.FullName);
        var group = editors[PhysicalEditorGroup];
        bool openFile = !location.Function.HasValue || !string.Equals(physicalFile, file.FullName, StringComparison.OrdinalIgnoreCase);
        if (openFile) await OpenGameFileEditor(file);
        if (closing || group != editors[PhysicalEditorGroup] || openFile && !group.IsCurrent(file.FullName)) return;
        if (location.Function is uint function)
        {
            await OpenExecutableCppAsync(function, location.Rva, location.Name ?? $"sub_{function:X}", focus: true);
            return;
        }
        GameFunctionsView.FocusExecutableListing();
        GameFunctionsView.OpenCodeAssemblyLocation(location.Rva, location.FileOffset, location.SectionHeader);
    }
}
