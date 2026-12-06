using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private int cppStickyLastLine;
    private int cppReferenceLine = -1;
    private DispatcherOperation? cppStickyRefresh;

    private void InitializeCppStickyDeclaration()
    {
        var view = CppEditor.TextArea.TextView;
        view.ScrollOffsetChanged += (_, _) => QueueCppStickyRefresh();
        view.VisualLinesChanged += (_, _) => QueueCppStickyRefresh();
        view.SizeChanged += (_, _) => QueueCppStickyRefresh();
        CppEditor.IsVisibleChanged += (_, _) => QueueCppStickyRefresh();
        CppEditor.Loaded += (_, _) => QueueCppStickyRefresh();
    }

    private void SetCppStickyDeclaration(CppCodeEditor editor, (int FirstLine, int LastLine, int LastColumn)? declaration)
    {
        if (!ReferenceEquals(editor, CppEditor)) return;
        cppReferenceLine = declaration?.FirstLine ?? -1;
        editor.SetReferenceLens(cppReferenceLine, cppReferenceCount);
        CppStickyDeclarationLines.Children.Clear();
        cppStickyLastLine = 0;
        if (declaration is { } span)
        {
            for (int line = span.FirstLine; line <= span.LastLine; line++)
            {
                if (editor.CodeLine(line) is not { } text) break;
                if (line == span.LastLine) text = text[..Math.Min(text.Length, span.LastColumn)].TrimEnd();
                if (!string.IsNullOrWhiteSpace(text)) cppStickyLastLine = line + 1;
                if (line == span.LastLine && string.IsNullOrWhiteSpace(text)) break;
                var heading = CppCodeEditor.HighlightFragment(text);
                heading.TextWrapping = TextWrapping.NoWrap;
                CppStickyDeclarationLines.Children.Add(heading);
            }
        }
        QueueCppStickyRefresh();
    }

    private void QueueCppStickyRefresh()
    {
        if (cppStickyRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        cppStickyRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshCppStickyDeclaration);
    }

    private void RefreshCppStickyDeclaration()
    {
        var view = CppEditor.TextArea.TextView;
        // 等整段声明离开视口后再固定，避免多行签名在顶部出现两次。
        bool show = CppEditor.IsVisible && view.IsArrangeValid && cppStickyLastLine > 0 &&
            cppStickyLastLine < CppEditor.Document.LineCount &&
            view.VerticalOffset + .5 >= view.GetVisualTopByDocumentLine(cppStickyLastLine + 1);
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (CppStickyDeclaration.Visibility != visibility) CppStickyDeclaration.Visibility = visibility;
        if (!show) return;

        double left = Math.Max(0, view.TranslatePoint(default, CppPage).X);
        var margin = new Thickness(left, 0, Math.Max(0, CppPage.ActualWidth - left - view.ActualWidth), 0);
        if (CppStickyDeclarationViewport.Margin != margin) CppStickyDeclarationViewport.Margin = margin;
        CppStickyDeclarationScroll.X = -view.HorizontalOffset;
    }
}
