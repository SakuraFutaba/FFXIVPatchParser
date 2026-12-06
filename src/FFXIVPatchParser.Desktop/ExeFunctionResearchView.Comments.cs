using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private FunctionCommentStore? functionComments;
    private string? failedCommentBuild;

    private FunctionCommentStore? GetFunctionComments(bool retry = false)
    {
        if (index is not { } current) return null;
        if (functionComments?.Sha256 == current.Sha256) return functionComments;
        if (failedCommentBuild == current.Sha256 && !retry) return null;
        try
        {
            functionComments = new(Path.Combine(Workspace.Temp, "ui", "function-comments"), current.Sha256);
            failedCommentBuild = null;
            return functionComments;
        }
        catch (Exception ex) when (IsCommentFileError(ex))
        {
            failedCommentBuild = current.Sha256;
            MainWindow.Notify(this, "读取函数注释失败：" + ex.Message);
            return null;
        }
    }

    private string? GetAssemblyComment(uint rva) => GetFunctionComments()?.Get(FunctionCommentAnchor.Assembly(rva));

    private bool EditAssemblyComment(uint rva) =>
        EditFunctionComment(FunctionCommentAnchor.Assembly(rva), $"汇编 · RVA 0x{rva:X}");

    private static FunctionCommentAnchor? ImageDataAnchor(ClientImageRow row) => row.Rva is { } rva
        ? new FunctionCommentAnchor("imageData", rva) : row.FileOffset is { } offset
            ? new FunctionCommentAnchor("fileData", checked((uint)offset)) : null;

    private string? GetImageDataComment(ClientImageRow row) =>
        (ImageDataAnchor(row) is { } anchor ? GetFunctionComments()?.Get(anchor) : null) ?? row.DefaultComment;

    private bool EditImageDataComment(ClientImageRow row, string address) =>
        ImageDataAnchor(row) is { } anchor && EditFunctionComment(anchor, $"{row.Section} · {address}", defaultText: row.DefaultComment);

    private IReadOnlyDictionary<int, string> GetCppLineComments(bool reviewed, IReadOnlyList<ClientDecompiledLine> lines) =>
        analysis is { } current && GetFunctionComments() is { } store
            ? store.GetCppLines(reviewed, current.Entry.Rva, lines) : new Dictionary<int, string>();

    private bool EditCppComment(bool reviewed, int lineIndex, ClientDecompiledLine line, string? defaultComment) =>
        analysis is { } current && EditFunctionComment(FunctionCommentAnchor.Cpp(reviewed, current.Entry.Rva, lineIndex, line),
            $"{(reviewed ? "人工整理" : "C++")} · {current.Entry.Name} · 第 {lineIndex + 1} 行", defaultText: defaultComment);

    private bool EditFunctionComment(FunctionCommentAnchor anchor, string location, bool rename = false, string? defaultText = null)
    {
        if (GetFunctionComments(retry: true) is not { } store) return false;
        string? original = store.Get(anchor);
        var editor = new TextBox
        {
            Text = original ?? defaultText ?? "", AcceptsReturn = !rename, TextWrapping = rename ? TextWrapping.NoWrap : TextWrapping.Wrap,
            VerticalContentAlignment = rename ? VerticalAlignment.Center : VerticalAlignment.Top,
            VerticalScrollBarVisibility = rename ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            MaxLength = rename ? 128 : 0
        };
        AutomationProperties.SetName(editor, rename ? "符号名称" : "注释内容");
        if (rename)
        {
            editor.Tag = "输入新名称，清空后恢复原名";
            editor.SetResourceReference(StyleProperty, "SearchTextBox");
            editor.VerticalAlignment = VerticalAlignment.Top;
        }
        var panel = new DockPanel { Margin = new Thickness(12) };
        var title = new TextBlock { Text = location, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(title, Dock.Top);
        panel.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 60 };
        var save = new Button { Content = "保存", IsDefault = rename, MinWidth = 60, Margin = new Thickness(6, 0, 0, 0),
            ToolTip = rename ? "Enter" : "Ctrl+Enter" };
        save.SetResourceReference(StyleProperty, "Primary");
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var error = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(error, Dock.Bottom);
        panel.Children.Add(error);
        panel.Children.Add(editor);
        var dialog = new Window { Title = rename ? "重命名符号" : "编辑注释", Owner = Window.GetWindow(this), Content = panel,
            Width = 460, Height = rename ? 174 : 235, MinWidth = 300, MinHeight = rename ? 160 : 185, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        bool changed = false;
        save.Click += (_, _) => Save();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Save();
            }
        };
        dialog.ContentRendered += (_, _) => { editor.Focus(); if (rename) editor.SelectAll(); else editor.CaretIndex = editor.Text.Length; };
        return dialog.ShowDialog() == true && changed;

        void Save()
        {
            try
            {
                string value = rename ? editor.Text.Trim() : editor.Text;
                if (rename && string.Equals(value, defaultText, StringComparison.Ordinal))
                {
                    dialog.DialogResult = true;
                    return;
                }
                if (rename && value.Length > 0 && (!char.IsAsciiLetter(value[0]) && value[0] != '_' ||
                    value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')))
                    throw new IOException("名称只能包含英文字母、数字和下划线，开头不能是数字。");
                if (!rename && defaultText != null &&
                    string.Equals(value.ReplaceLineEndings("\n").TrimEnd(), defaultText.ReplaceLineEndings("\n").TrimEnd(), StringComparison.Ordinal))
                    value = "";
                changed = store.Save(anchor, original, value);
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (IsCommentFileError(ex))
            {
                error.Text = (rename ? "保存名称失败：" : "保存注释失败：") + ex.Message;
                error.Visibility = Visibility.Visible;
            }
        }
    }

    private static bool IsCommentFileError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
}
