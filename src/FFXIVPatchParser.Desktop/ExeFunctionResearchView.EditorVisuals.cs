using System.Windows.Controls;
using System.Windows.Documents;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private void InitializeCodeSemanticRanges()
    {
        AssemblySemanticRangeAtOffset = AssemblySemanticRange;
        CppEditor.TextChanged += (_, _) => EndPointerHover();
    }

    private static (int Start, int Length) CppTokenRange(CppCodeEditor editor, CodeToken token)
    {
        if ((uint)token.Line >= (uint)editor.Document.LineCount) return default;
        var line = editor.Document.GetLineByNumber(token.Line + 1);
        var span = token.HoverSpan;
        return span.Start >= 0 && span.Length > 0 && span.Start <= line.Length - span.Length
            ? (line.Offset + span.Start, span.Length) : default;
    }

    private void ClearCodePointerRanges()
    {
        CppEditor.SetHoverRange(0, 0);
        SetAssemblyHoverRange(null);
    }

    private void SetCppPointerRange(CppCodeEditor editor, CodeToken token)
    {
        SetAssemblyHoverRange(null);
        var span = CppTokenRange(editor, token);
        editor.SetHoverRange(span.Start, span.Length);
    }

    private void SetAssemblyPointerRange(AssemblySyntaxText cell, Run run) => SetAssemblyLinkedRanges(cell, run);

    private static (int Start, int Length)? AssemblyRunRange(TextBlock block, Run target)
    {
        int offset = 0;
        foreach (var run in block.Inlines.OfType<Run>())
        {
            if (ReferenceEquals(run, target)) return AssemblyRunContentRange(run, offset);
            offset += run.Text.Length;
        }
        return null;
    }

    private static (int Start, int Length)? AssemblyRunContentRange(Run run, int offset) =>
        TrimAssemblyHighlight(run.Text.AsSpan(), offset);

    private static (int Start, int Length)? TrimAssemblyHighlight(ReadOnlySpan<char> text, int offset)
    {
        int start = 0, end = text.Length;
        while (start < end && (char.IsWhiteSpace(text[start]) || text[start] == '·')) start++;
        while (end > start && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] == '·')) end--;
        return end > start ? (offset + start, end - start) : null;
    }

    private (int Start, int Length)? AssemblySemanticRange(TextBlock block, int offset)
    {
        if (AssemblyAddressRange(block) is { } address) return address;
        if (block is not AssemblySyntaxText cell) return null;
        int start = 0;
        foreach (var run in block.Inlines.OfType<Run>())
        {
            int end = start + run.Text.Length;
            if (offset >= start && offset < end)
                return AssemblyHasSemanticHelp(cell, run) ? AssemblyRunContentRange(run, start) : null;
            start = end;
        }
        return null;
    }

    private bool AssemblyHasSemanticHelp(AssemblySyntaxText cell, Run run)
    {
        if (cell.DataContext is not AssemblyRow row || run.Tag is not ClientInstructionTokenKind kind ||
            kind is ClientInstructionTokenKind.OperandQualifier or ClientInstructionTokenKind.MemoryValueLabel or
                ClientInstructionTokenKind.ReferenceCount or ClientInstructionTokenKind.JumpCount ||
            IsAssemblyAnnotationRun(run) || AssemblyRunContentRange(run, 0) == null) return false;
        if (kind == ClientInstructionTokenKind.Punctuation && run.Text.AsSpan().Trim() is not ("[" or "]") &&
            !(run.Text is "+" or "-" && run.NextInline is Run { Tag: ClientInstructionTokenKind.Number })) return false;
        if (row.IsFunctionDeclaration) return kind == ClientInstructionTokenKind.FunctionSymbol;
        return IsMachineText(cell) || row.IsInstruction || row.ImageRow?.DosInstruction != null ||
            row.ImageRow is { Field: not null } or { RichEntry: not null } or { DosInstruction: not null } or { PointerTargetRva: not null };
    }
}
