using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public sealed record ExeTableReference(string Sheet, uint? RowId = null, int? Column = null);

public partial class ExeFunctionResearchView
{
    private static readonly Regex CodeWords = new(
        """//[^\r\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<word>\b(?:[A-Za-z_][A-Za-z_0-9]*(?:::[A-Za-z_][A-Za-z_0-9]*)*|(?:0[xX][0-9a-fA-F]+|[0-9]+)[uUlL]*)\b)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActionJobCategoryRead = new(
        @"\bReadU8\s*\(\s*action\s*,\s*(?<offset>51|0x33)\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TraitJobCategoryRead = new(
        @"\bReadU8\s*\(\s*trait\s*,\s*(?:15|0x0[fF])\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JobLookupLimit = new(@"\bjob\s*>=\s*(?<limit>46)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CategoryJobFlag = new(@"\bReadU8\s*\(\s*category\s*,\s*4\s*\+\s*job\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActionIdEquality = new(@"\bactionId\s*(?:==|!=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ClassJobIdEquality = new(@"\bclassJobId\s*(?:==|!=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record CodeToken(int Line, string Text, Group Word)
    {
        public string Name => Word.Value;
        public string Leaf => Name[(Name.LastIndexOf(':') + 1)..];
        public bool TryReadId(out uint id)
        {
            id = 0;
            return (Word.Index == 0 || Text[Word.Index - 1] != '.') &&
                (Word.Index + Word.Length == Text.Length || Text[Word.Index + Word.Length] != '.') &&
                TryCodeNumber(Name, out id);
        }
    }

    private sealed record CodeHelp(string Title, ClientFunctionDocumentation Doc, ExeTableReference? Table = null);
    private (FrameworkElement Owner, CodeHelp Help, ToolTip Tip)? codeHelpHover;

    public event EventHandler<ExeTableReference>? TableNavigateRequested;

    private static CodeToken? TokenAt(CppCodeEditor editor, Point point)
    {
        if (!editor.TryCodeLocation(point, out int line, out int column, out string text)) return null;
        foreach (Match match in CodeWords.Matches(text))
            if (match.Groups["word"] is { Success: true } word && column >= word.Index && column < word.Index + word.Length)
                return new(line, text, word);
        return null;
    }

    private bool ShowCodeHelpUnderPointer(FrameworkElement view, object? target)
    {
        CodeHelp? help = view is CppCodeEditor editor && TokenAt(editor, Mouse.GetPosition(editor.TextArea.TextView)) is { } token
            ? GetCppHelp(token)
            : target is Run { Tag: ClientInstructionTokenKind.FunctionSymbol, Parent: AssemblySyntaxText { DataContext: AssemblyRow row } } &&
                row.Instruction.TargetRva is { } rva ? FunctionHelpAt(rva) : null;
        if (help == null) { CloseCodeHelp(); return false; }
        if (codeHelpHover is { } current && current.Owner == view &&
            current.Help.Title == help.Title && current.Help.Doc.Summary == help.Doc.Summary) return true;
        CloseInstructionTooltip();
        var tip = new ToolTip
        {
            PlacementTarget = view, Placement = PlacementMode.MousePoint, IsHitTestVisible = false,
            Content = CodeHelpContent(help)
        };
        codeHelpHover = (view, help, tip);
        tip.IsOpen = true;
        return true;
    }

    private void CloseCodeHelp()
    {
        if (codeHelpHover is { } active) active.Tip.IsOpen = false;
        codeHelpHover = null;
    }

    private FrameworkElement CodeHelpContent(CodeHelp help)
    {
        var panel = new StackPanel { MaxWidth = 460 };
        var heading = InstructionTipText(help.Title);
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "DisassemblyFont");
        heading.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(help.Doc.Summary))
            panel.Children.Add(InstructionTipText(help.Doc.Summary, new Thickness(0, 6, 0, 0)));
        foreach (var parameter in help.Doc.Parameters)
        {
            var line = InstructionTipText("", new Thickness(0, 3, 0, 0));
            line.Inlines.Add(new Run(parameter.Name + "  ") { FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Run(parameter.Description));
            panel.Children.Add(line);
        }
        if (!string.IsNullOrWhiteSpace(help.Doc.Returns))
            panel.Children.Add(InstructionTipText("返回  " + help.Doc.Returns, new Thickness(0, 6, 0, 0)));
        if (help.Table is { } table)
            panel.Children.Add(InstructionTipText("Ctrl+单击打开 " + table.Sheet, new Thickness(0, 6, 0, 0)));
        return panel;
    }

    private CodeHelp? GetCppHelp(CodeToken token)
    {
        var field = ActionJobCategoryRead.Match(token.Text);
        if (IsFieldToken(token, field))
            return new("Action.ClassJobCategory · 0x33", new(
                "从 Action 行起点向后 51 字节，读取一个无符号字节。这个值是 ClassJobCategory 的行 ID。它在国服 7.59 的 EXH 定义中是第 50 列。",
                [], "职业分类行 ID。"), new("Action", Column: 50));
        if (IsFieldToken(token, TraitJobCategoryRead.Match(token.Text)))
            return new("Trait.ClassJobCategory · 0x0F", new("从 Trait 行读取职业分类行 ID。", [], ""), new("Trait"));
        if (IsFieldToken(token, CategoryJobFlag.Match(token.Text)))
            return new("ClassJobCategory 职业标志", new("分类行的前 4 字节存放名称引用。职业标志从偏移 4 开始，每个职业各占 1 字节，所以用 4 加职业 ID 定位。", [], "0 表示该职业不在分类内，非零表示允许。"), new("ClassJobCategory"));

        if (JobLookupLimit.Match(token.Text).Groups["limit"] is { Success: true } limit && limit.Index == token.Word.Index)
            return new("职业权限表的上界", new("46 是排他的容量边界。国服 7.59 的 ClassJob 表没有第 46 行，44、45 是空白占位。达到上界时保留计时器当前的激活状态。", [], ""), new("ClassJob"));
        if (token.TryReadId(out uint id) && id == 0xE0000000 &&
            (token.Text.Contains("HasStatus(", StringComparison.Ordinal) || token.Text.Contains("GetStatusIndex(", StringComparison.Ordinal)))
            return new("状态来源 · 0xE0000000", new("查询状态时使用的默认来源值，表示不限制由哪个对象施加。", [], ""));

        if (!IsFollowingCall(token.Text, token.Word)) return null;
        if (token.Leaf == "ReadClassJobCategory")
            return new("ReadClassJobCategory(categoryId)", new("按行 ID 在 ClassJobCategory 表读取职业分类。",
                [new("categoryId", "职业分类行 ID。")], "用于检查哪些职业可用的分类行。"), CppTableLink(token));
        if (token.Leaf == "ReadU8")
            return new("ReadU8(base, offset)", new("从内存起点偏移指定字节，再读取 1 个无符号字节。",
                [new("base", "结构体或表行起点。"), new("offset", "以字节为单位的偏移。")], "0 到 255。"));
        if (token.Leaf == "GetAgentByInternalId")
            return new("AgentModule::GetAgentByInternalId(agentId)", new("按内部 AgentId 取得界面模块对应的 Agent。",
                [new("agentId", "FFCS AgentId 枚举中的内部编号。")], "Agent 指针，未取得时返回空指针。"));
        if (token.Leaf is "AddActionLogMessage" or "AddLogMessage" or "AddLogMessage3Params")
            return new("BattleLog::" + token.Leaf, new("用 LogMessage 的模板和传入的格式化参数写入战斗日志。",
                [new("logMessageId", "LogMessage 表的行 ID。"), new("source", "消息来源对象。"),
                 new("value1…value4", "替换日志模板占位符的值，具体参数数目取决于入口。")], "无返回值。"), CppTableLink(token));

        if (TryCppSymbol(token.Leaf, out uint address) && FunctionHelpAt(address) is { } named)
            return named with { Table = CppTableLink(token) };
        if (index is not { } current) return null;
        if (cppDocument is { } document && token.Line < document.Lines.Count)
            foreach (uint anchor in document.Lines[token.Line].Rvas)
                if (AddressAtInstruction(anchor) is { } called && current.FindFunction(called) is { } entry &&
                    entry.Rva == called && Leaf(entry.Name) == token.Leaf && FunctionHelp(entry) is { } help)
                    return help with { Table = CppTableLink(token) };
        return FindUniqueCuratedFunction(token.Leaf) is { } function && FunctionHelp(function) is { } result
            ? result with { Table = CppTableLink(token) } : null;
    }

    private ClientFunctionEntry? FindUniqueCuratedFunction(string name)
    {
        if (index is not { } current) return null;
        ClientFunctionEntry? found = null;
        foreach (var entry in current.Functions)
        {
            if (Leaf(entry.Name) != name) continue;
            if (found != null) return null;
            found = entry;
        }
        return found;
    }

    private CodeHelp? FunctionHelpAt(uint rva) => index?.FindFunction(rva) is { } entry && entry.Rva == rva ? FunctionHelp(entry) : null;

    private static CodeHelp? FunctionHelp(ClientFunctionEntry entry)
    {
        var doc = entry.FunctionDocumentation;
        if (doc == null && entry.CppPseudocode.Count > 0) doc = new(entry.Title, [], "");
        if (doc == null) return null;
        string title = entry.CppPseudocode.Select(line => line.Text.Trim()).FirstOrDefault(text =>
            !text.StartsWith("//", StringComparison.Ordinal) && text.Contains('(')) ?? entry.Name;
        return new(title.Split("//", 2, StringSplitOptions.None)[0].Trim().TrimEnd('{').TrimEnd(), doc);
    }

    private static string Leaf(string name) => name[(Math.Max(name.LastIndexOf('.'), name.LastIndexOf(':')) + 1)..];

    private bool HasActionOnlyParameter => analysis?.Entry.Name is { } name &&
        Leaf(name) is "GetMaxCharges" or "GetAdjustedActionId" or "CanUseActionOnTarget";

    private static bool IsFieldToken(CodeToken token, Match field) => field.Success &&
        (token.Leaf == "ReadU8" || token.TryReadId(out _)) &&
        field.Index <= token.Word.Index && token.Word.Index < field.Index + field.Length;

    private static bool IsFollowingCall(string text, Group word) =>
        text.AsSpan(word.Index + word.Length).TrimStart() is ['(', ..];

    private static bool TryCodeNumber(string text, out uint id) =>
        TryLiteral(text.TrimEnd('u', 'U', 'l', 'L'), out id);

    private static (string Kind, uint Id)? FindCppReference(CodeToken token, bool reviewed)
    {
        if (!token.TryReadId(out uint id)) return null;
        (string Kind, uint Id)? reference = null;
        foreach (Match match in CodeWords.Matches(token.Text))
        {
            if (match.Groups["word"] is not { Success: true } call || call.Index >= token.Word.Index) continue;
            if (!TryLiteralArgument(token.Text, call, token.Word, out int argument)) continue;
            string name = Leaf(call.Value);
            if (argument == 1 && name is "ReadAction" or "ReadTrait" or "ReadClassJobCategory")
                reference = (name[4..], id);
            bool instanceSyntax = token.Text.AsSpan(0, call.Index).TrimEnd().EndsWith("->", StringComparison.Ordinal) ||
                token.Text.AsSpan(0, call.Index).TrimEnd().EndsWith(".", StringComparison.Ordinal);
            foreach (var known in ClientCallArgument.Verified)
                if (argument == known.Position - (instanceSyntax && known.Instance ? 1 : 0) &&
                    (known.Matches(call.Value) || call.Value == Leaf(known.Symbol)))
                    reference = (known.Kind, id);
        }
        if (reference != null) return reference;
        string prefix = token.Text[..token.Word.Index];
        if (ClassJobIdEquality.IsMatch(prefix)) return ("ClassJob", id);
        return reviewed && ActionIdEquality.IsMatch(prefix) ? ("Action", id) : null;
    }

    private static bool TryLiteralArgument(string text, Group name, Group number, out int argument)
    {
        argument = 1;
        int start = name.Index + name.Length;
        while (start < number.Index && char.IsWhiteSpace(text[start])) start++;
        if (start >= number.Index || text[start] != '(') return false;
        int position = start + 1, depth = 0, argumentStart = position;
        for (; position < number.Index; position++)
        {
            switch (text[position])
            {
                case '(': case '[': case '{': depth++; break;
                case ')': case ']': case '}': if (--depth < 0) return false; break;
                case ',' when depth == 0: argument++; argumentStart = position + 1; break;
            }
        }
        return depth == 0 && text.AsSpan(argumentStart, number.Index - argumentStart).Trim().IsEmpty &&
            text.AsSpan(number.Index + number.Length).TrimStart() is [',' or ')', ..];
    }

    private static ExeTableReference? CppTableLink(CodeToken token)
    {
        if (IsFieldToken(token, ActionJobCategoryRead.Match(token.Text))) return new("Action", Column: 50);
        if (IsFieldToken(token, TraitJobCategoryRead.Match(token.Text))) return new("Trait");
        if (IsFieldToken(token, CategoryJobFlag.Match(token.Text))) return new("ClassJobCategory");
        if (JobLookupLimit.Match(token.Text).Groups["limit"] is { Success: true } limit && limit.Index == token.Word.Index)
            return new("ClassJob");
        if (!IsFollowingCall(token.Text, token.Word)) return null;
        string? sheet = token.Leaf switch
        {
            "ReadAction" => "Action",
            "ReadTrait" => "Trait",
            "ReadClassJobCategory" => "ClassJobCategory",
            "AddActionLogMessage" or "AddLogMessage" or "AddLogMessage3Params" => "LogMessage",
            _ => null
        };
        if (sheet == null) return null;
        var argument = token.Text.AsSpan(token.Word.Index + token.Word.Length).TrimStart()[1..];
        int end = argument.IndexOfAny(',', ')');
        return new(sheet, end >= 0 && TryCodeNumber(argument[..end].Trim().ToString(), out uint id) ? id : null);
    }

    private static bool IsNavigableReference(string kind) =>
        kind is "Action" or "Status" or "Trait" or "ClassJob" or "ClassJobCategory" or "LogMessage";

    private ExeTableReference? TableReferenceAtPointer(CppCodeEditor editor)
    {
        if (TokenAt(editor, Mouse.GetPosition(editor.TextArea.TextView)) is not { } token) return null;
        if (CppTableLink(token) is { } table) return table;
        if (FindCppReference(token, cppDocument?.IsReviewed == true && HasActionOnlyParameter) is { } reference && IsNavigableReference(reference.Kind))
            return new(reference.Kind, reference.Id);
        if (!token.TryReadId(out uint id) || cppDocument is not { } doc || (uint)token.Line >= (uint)doc.Lines.Count ||
            instructionReferences is not { } references) return null;
        var anchors = doc.Lines[token.Line].Rvas.Concat(doc.GameIdRvasByLine.GetValueOrDefault(token.Line) ?? []);
        var matches = anchors.SelectMany(rva => references.GetValueOrDefault(rva) ?? [])
            .Where(reference => reference.Id == id && IsNavigableReference(reference.Kind)).Select(reference => reference.Kind).Distinct().ToArray();
        return matches.Length == 1 ? new(matches[0], id) : null;
    }

    private void CppTableLinkClicked(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || sender is not CppCodeEditor editor ||
            TableReferenceAtPointer(editor) is not { } target) return;
        e.Handled = true;
        CloseInstructionTooltip();
        TableNavigateRequested?.Invoke(this, target);
    }
}
