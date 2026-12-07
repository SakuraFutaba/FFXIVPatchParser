using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record LookupRow(uint? Rva, long? FileOffset, bool Executable, string Type, string Caption, string Preview)
    {
        public string Address => Rva is { } rva ? Hex(rva) : "";
        public string Offset => FileOffset is { } offset ? Hex(offset) : "";
    }


    private void OpenSelectedReferences(object sender, RoutedEventArgs e)
    {
        if (assemblyContextRow is { } row)
            ShowAddressReferences(row.IsInstruction ? AddressFromInstruction(row.Instruction) ?? row.Instruction.Rva :
                row.ImageRow?.FunctionDeclaration?.Rva ?? row.ImageRow?.Rva, new(Row: row));
    }

    private void ShowAddressReferences(uint? address, ReferencePeekAnchor? source = null)
    {
        if (index is not { } current || address is not { } target) return;
        var anchor = source ?? (currentPage == "cpp" ? new(CppLine: CppEditor.CaretLine) : new(Row: AssemblyRows.SelectedItem as AssemblyRow));
        if (imageListing is { } listing)
        {
            ShowIndexedReferences(current, listing, target, 1, anchor);
            return;
        }
        var active = analysis;
        var name = LocalSymbolName(target) ?? current.FindSymbolNames(target).FirstOrDefault();
        ShowReferencePeek(name == null ? $"引用 · {Hex(target)}" : $"引用 · {name} · {Hex(target)}", current,
            token => current.ReadAddressReferences(target, active, token)
                .Select(row => new LookupRow(row.Rva, null, true, row.Kind,
                    LocalSymbolName(row.FunctionRva) ?? row.Function, row.Instruction)).ToArray(), anchor);
    }

    private void FunctionListGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is ListBoxItem item) InputMethod.SetIsInputMethodEnabled(item, false);
    }

    private void CppShortcutSurfaceLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is CppCodeEditor editor) InputMethod.SetIsInputMethodEnabled(editor.TextArea, false);
    }

    private bool HandleWorkspaceKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || index == null || e.OriginalSource is TextBox or ComboBoxItem) return false;
        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.ImeProcessed && e.ImeProcessedKey == Key.G) key = Key.G;
        var editor = currentPage == "cpp" ? CppEditor : null;
        bool useDirectory = sender == FunctionList;
        if ((modifiers == ModifierKeys.Alt && key is Key.B or Key.T or Key.I) ||
            (key == Key.B && modifiers == (ModifierKeys.Alt | ModifierKeys.Shift)))
        {
            e.Handled = true;
            ShowExeSearch(key switch { Key.T => ExeSearchKind.Text, Key.I => ExeSearchKind.Value, _ => ExeSearchKind.Signature });
        }
        else if (modifiers == ModifierKeys.None && key == Key.G)
        {
            e.Handled = true;
            OpenAddressJump();
        }
        else if (modifiers == ModifierKeys.None && key is Key.N or Key.X or Key.F12)
        {
            e.Handled = true;
            if (key == Key.F12) JumpToFunctionOrFindReferences(editor, useDirectory);
            else if (key == Key.X) ShowAddressReferences(AddressForCodeOperation(editor, useDirectory));
            else if (editor != null && !useDirectory)
                RenameCppTarget(editor, CppRenameAt(editor, editor.CaretLine, editor.TextArea.Caret.Column - 1, includeEnd: true));
            else RenameAddress(AddressForCodeOperation(useDirectory: useDirectory, rename: true));
        }
        else if (key is Key.OemQuestion or Key.Divide && modifiers == ModifierKeys.None && !useDirectory)
        {
            e.Handled = true;
            if (editor != null) EditCppCommentAt(editor, editor.CaretLine);
            else if (AssemblyRows.SelectedItem is AssemblyRow row) UpdateAssemblyComment(row);
            else e.Handled = false;
        }
        return e.Handled;
    }
}
