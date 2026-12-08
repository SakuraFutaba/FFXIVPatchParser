using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public sealed record ExeTableReference(string Sheet, uint? RowId = null, int? Column = null);

public partial class ExeFunctionResearchView
{
    private static readonly Regex CodeWords = new(
        """//[^\r\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<word>(?<![\w.])(?:(?:[0-9][0-9']*\.[0-9']*|\.[0-9][0-9']*)(?:[eE][+-]?[0-9][0-9']*)?|[0-9][0-9']*[eE][+-]?[0-9][0-9']*)[fFlL]?(?!\w)|\b(?:[A-Za-z_][A-Za-z_0-9]*(?:::[A-Za-z_][A-Za-z_0-9]*)*|(?:0[xX][0-9a-fA-F']+|0[bB][01']+|[0-9][0-9']*)[uUlL]*)\b)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActionJobCategoryRead = new(
        @"\b(?:ReadU8\s*\(\s*action\s*,\s*(?:51|0x33)\s*\)|action(?:Row)?->(?<member>ClassJobCategory)\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TraitJobCategoryRead = new(
        @"\b(?:ReadU8\s*\(\s*trait\s*,\s*(?:15|0x0[fF])\s*\)|trait(?:Row)?->(?<member>ClassJobCategory)\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JobLookupLimit = new(@"\bjob\s*>=\s*(?<limit>46)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CategoryJobFlag = new(@"\bReadU8\s*\(\s*category\s*,\s*4\s*\+\s*job\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActionCostMember = new(@"\baction(?:Row|Data)?->(?<member>PrimaryCostType|PrimaryCostValue|StatusGainSelf)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TypedIdBeforeLiteral = new(
        @"\b(?<name>classJobId|statusId|traitId|spellId|actionId|param_2|sourceActionId|targetActionId|inputActionId|adjustedActionId|replacementActionId)\s*(?<operator>==|!=|=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex ActionIdReturn = new(@"\breturn\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ActionIdReturnedVariable = new(@"\breturn\s+(?<name>[A-Za-z_]\w*)\s*;",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ReturnValueAssignment = new(@"\b(?<name>[A-Za-z_]\w*)\s*(?<![=!<>])=(?!=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex IntegralLiteralCast = new(
        @"^\(\s*(?:u?int(?:8|16|32|64)_t|u?int|u?short|u?longlong|byte|unsigned\s+(?:char|short|int|long\s+long))\s*\)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CommentGameIds = new(
        @"(?:(?<![A-Za-z0-9_])(?<kind>[A-Z][A-Za-z]*)[ \t]+|(?<kind>技能|状态|特性|职业)[ \t]*(?:ID[ \t]*)?)#?(?<id>[0-9]+)(?![A-Za-z0-9_])(?:「[^」\r\n]*」)?(?:[ \t]*(?:、|或|和)[ \t]*#?(?<id>[0-9]+)(?![A-Za-z0-9_])(?:「[^」\r\n]*」)?)*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex GeneratedCommentId = new(
        @"^(?<kind>[A-Z][A-Za-z]*) #(?<id>[0-9]+)(?: |$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record CodeToken(int Line, string Text, Group Word)
    {
        public int Column { get; init; } = -1;
        public string Name => Word.Value;
        public string Leaf => Name[(Name.LastIndexOf(':') + 1)..];
        public (int Start, int Length) HoverSpan
        {
            get
            {
                int offset = Column - Word.Index;
                if ((uint)offset >= (uint)Name.Length || Name[offset] == ':') return (Word.Index, Word.Length);
                int start = Name.LastIndexOf(':', offset) + 1;
                int end = Name.IndexOf(':', offset);
                return (Word.Index + start, (end < 0 ? Name.Length : end) - start);
            }
        }
        public bool TryReadId(out uint id)
        {
            id = 0;
            return (Word.Index == 0 || Text[Word.Index - 1] != '.') &&
                (Word.Index + Word.Length == Text.Length || Text[Word.Index + Word.Length] != '.') &&
                TryCodeNumber(Name, out id);
        }
    }

    private sealed record CodeHelp(string Title, ClientFunctionDocumentation Doc, ExeTableReference? Table = null, bool IsType = false, bool CanOpenType = false);
    private (FrameworkElement Anchor, Rect Bounds, CodeHelp Help, ToolTip Tip)? codeHelpHover;

    public event EventHandler<ExeTableReference>? TableNavigateRequested;

    private static CodeToken? TokenAt(CppCodeEditor editor, Point point)
    {
        if (!editor.TryCodeLocation(point, out int line, out int column, out string text)) return null;
        return TokenAt(line, column, text);
    }

    private static CodeToken? TokenAtCaret(CppCodeEditor editor)
    {
        if (editor.CodeLine(editor.CaretLine) is not { } text) return null;
        int column = editor.TextArea.Caret.Column - 1;
        return TokenAt(editor.CaretLine, column, text) ??
            (column > 0 ? TokenAt(editor.CaretLine, column - 1, text) : null);
    }

    private static CodeToken? TokenAt(int line, int column, string text)
    {
        foreach (Match match in CodeWords.Matches(text))
            if (match.Groups["word"] is { Success: true } word && column >= word.Index && column < word.Index + word.Length)
                return new(line, text, word) { Column = column };
        return null;
    }

    private bool ShowCodeHelpUnderPointer(FrameworkElement view, object? target)
    {
        if (view is CppCodeEditor editor && TokenAt(editor, Mouse.GetPosition(editor.TextArea.TextView)) is { } token &&
            GetCppHelp(token) is { } cppHelp)
        {
            bool shown = ShowCodeHelp(editor.TextArea.TextView, CppHoverBounds(editor, token), cppHelp);
            if (shown) SetCppPointerRange(editor, token);
            else ClearCodePointerRanges();
            return shown;
        }
        if (target is Run { Parent: AssemblySyntaxText instructionText } run &&
            GetAssemblyFunctionHelp(run) is { } functionHelp)
        {
            return ShowCodeHelp(instructionText, AssemblyHoverBounds(instructionText, run), functionHelp);
        }
        CloseCodeHelp();
        return false;
    }

    private CodeHelp? GetAssemblyFunctionHelp(Run run)
    {
        if (run is not { Tag: ClientInstructionTokenKind.FunctionSymbol,
                Parent: AssemblySyntaxText { DataContext: AssemblyRow row } } || IsAssemblyAnnotationRun(run)) return null;
        if (row.ImageRow?.FunctionDeclaration is { } declaration)
            return FunctionHelpAt(declaration.Rva) ?? new(run.Text, new($"RVA {Hex(declaration.Rva)}", [], ""));
        return row.Instruction.TargetRva is { } rva ? FunctionHelpAt(rva) : null;
    }

    private bool ShowCodeHelp(FrameworkElement anchor, Rect bounds, CodeHelp help)
    {
        if (bounds.IsEmpty) { CloseCodeHelp(); return false; }
        if (codeHelpHover is { } current && current.Anchor == anchor && current.Bounds == bounds &&
            current.Help.Title == help.Title && current.Help.Doc.Summary == help.Doc.Summary) return true;
        CloseInstructionTooltip();
        CloseDefaultAssemblyTip();
        var tip = CreateCodeHover(anchor, bounds);
        tip.Content = CodeHelpContent(help);
        codeHelpHover = (anchor, bounds, help, tip);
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
        bool isBareSymbol = help.Title.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or ':' or '.');
        var heading = help.IsType
            ? CppCodeEditor.HighlightFragment(help.Title, Math.Max(help.Title.LastIndexOf(' '), help.Title.LastIndexOf(':')) + 1, "Type")
            : CppCodeEditor.HighlightFragment(help.Title, help.Title.Length - Leaf(help.Title).Length,
                isBareSymbol ? "Function" : null);
        panel.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(help.Doc.Summary))
            panel.Children.Add(InstructionTipText(help.Doc.Summary, new Thickness(0, 6, 0, 0)));
        foreach (var parameter in help.Doc.Parameters)
        {
            var line = InstructionTipText("", new Thickness(0, 3, 0, 0));
            line.Inlines.Add(new Run("@param  ") { Foreground = CodeEditorPalette.DocumentationTag });
            line.Inlines.Add(new Run(parameter.Name + "  ")
            {
                Foreground = CodeEditorPalette.Parameter, FontWeight = FontWeights.SemiBold
            });
            line.Inlines.Add(new Run(parameter.Description));
            panel.Children.Add(line);
        }
        if (!string.IsNullOrWhiteSpace(help.Doc.Returns))
        {
            var line = InstructionTipText("", new Thickness(0, 6, 0, 0));
            line.Inlines.Add(new Run("@return  ") { Foreground = CodeEditorPalette.DocumentationTag });
            line.Inlines.Add(new Run(help.Doc.Returns));
            panel.Children.Add(line);
        }
        if (help.CanOpenType)
            panel.Children.Add(InstructionTipText("Ctrl+单击打开类型定义", new Thickness(0, 6, 0, 0)));
        if (help.Table is { } table)
            panel.Children.Add(InstructionTipText("Ctrl+单击打开 " + table.Sheet, new Thickness(0, 6, 0, 0)));
        return panel;
    }

    private CodeToken SemanticToken(CodeToken token) =>
        CppEditor.OriginalNumberLocation(token.Line, token.Column < 0 ? token.Word.Index : token.Column) is { } original
            ? TokenAt(token.Line, original.Column, original.Text) ?? token : token;

    private CodeHelp? GetCppHelp(CodeToken token)
    {
        token = SemanticToken(token);
        if (GetCppFieldCard(token) is { } fieldCard)
            return new(fieldCard.Title, new(fieldCard.Detail, [], ""), fieldCard.Table);
        if (GetActionCostMemberHelp(token) is { } costMember) return costMember;
        var field = ActionJobCategoryRead.Match(token.Text);
        if (IsFieldToken(token, field))
            return new("Action.ClassJobCategory · 0x33", new(
                "从 Action 行起点向后 51 字节，读取一个无符号字节。这个值是 ClassJobCategory 的行 ID。它在国服 7.59 的 EXH 定义中是第 50 列。",
                [], "职业分类行 ID。"), new("Action", Column: 50));
        if (IsFieldToken(token, TraitJobCategoryRead.Match(token.Text)))
            return new("Trait.ClassJobCategory · 0x0F", new("从 Trait 行读取职业分类行 ID。", [], ""), new("Trait", Column: 4));
        if (IsCategoryJobFlag(token))
            return new("ClassJobCategory 职业标志", new("职业标志从行偏移 4 开始，每个职业各占 1 字节。用职业 ID 索引该位置。", [], "0 表示该职业不在分类内，非零表示允许。"), new("ClassJobCategory"));

        if (JobLookupLimit.Match(token.Text).Groups["limit"] is { Success: true } limit && limit.Index == token.Word.Index)
            return new("职业权限表的上界", new("46 是排他的容量边界。国服 7.59 的 ClassJob 表没有第 46 行，44、45 是空白占位。达到上界时保留计时器当前的激活状态。", [], ""), new("ClassJob"));
        if (token.TryReadId(out uint id) && id == 0xE0000000 &&
            (token.Text.Contains("HasStatus(", StringComparison.Ordinal) || token.Text.Contains("GetStatusIndex(", StringComparison.Ordinal)))
            return new("状态来源 · 0xE0000000", new("查询状态时使用的默认来源值，表示不限制由哪个对象施加。", [], ""));

        if (GetCppTypeHelp(token) is { } type) return type;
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
        if (token.Leaf == "HasPermission")
            return new("Conditions::HasPermission(permissionId, exclude1, exclude2)",
                new("用 Permission 行检查角色当前状态是否允许执行动作。",
                    [new("permissionId", "Permission 表行号。"), new("exclude1", "第一项不参与检查的状态，0 表示无排除项。"),
                     new("exclude2", "第二项不参与检查的状态，0 表示无排除项。")], "所有参与检查的状态均获许可时返回 true。"),
                new("Permission"));
        if (token.Leaf is "AddActionLogMessage" or "AddLogMessage" or "AddLogMessage3Params")
            return new("BattleLog::" + token.Leaf, new("用 LogMessage 的模板和传入的格式化参数写入战斗日志。",
                [new("logMessageId", "LogMessage 表的行 ID。"), new("source", "消息来源对象。"),
                 new("value1…value4", "替换日志模板占位符的值，具体参数数目取决于入口。")], "无返回值。"), CppTableLink(token));

        if (TryCppSymbol(token, out uint address) && FunctionHelpAt(address) is { } named)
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

    private string? CurrentCppFunctionName => analysis is { } active
        ? index?.FindVerifiedSymbolName(active.Entry.Rva) ?? active.Entry.Name : null;

    // 这些已核验的职业虚函数以职业量谱为第一个参数，第二个参数是技能编号。
    private static bool IsReviewedGaugeReplacement(string? name) => name != null && Leaf(name) is
        "MonkAdjustedAction" or "BardAdjustedAction" or "WhiteMageAdjustedAction" or "BlackMageAdjustedAction" or
        "SummonerAdjustedAction" or "ScholarAdjustedAction" or "NinjaAdjustedAction" or "DarkKnightAdjustedAction" or
        "AstrologianAdjustedAction" or "SamuraiAdjustedAction" or "RedMageAdjustedAction" or "DancerAdjustedAction" or
        "GunbreakerAdjustedAction" or "SageAdjustedAction" or "ViperAdjustedAction" or "PictomancerAdjustedAction" or
        "BeastmasterAdjustedAction";

    private static bool IsActionOnlyParameter(string? name) => name != null &&
        Leaf(name) is "GetMaxCharges" or "GetAdjustedActionId" or "CanUseActionOnTarget" or "GetExtraParamForSummonAction" or
            "GetActionRange" or "GetActionInRangeOrLoS" or "ResolveActionByContentFlag17" or "SummonerAdjustedAction" or
            "DancerAdjustedAction" or "ViperAdjustedAction" or "PictomancerAdjustedAction";

    private static bool IsActionIdResult(string? name) => name != null &&
        (Leaf(name) is "GetSpellIdForAction" or "GetAdjustedActionId" or "ResolveActionByContentFlag17" ||
         Leaf(name).EndsWith("AdjustedAction", StringComparison.Ordinal));

    private static bool IsLogMessageResult(string? name) => name?.Replace("::", ".", StringComparison.Ordinal) is { } symbol &&
        (symbol is "GetActionStatus" or "ActionManager.GetActionStatus" ||
         symbol.EndsWith(".ActionManager.GetActionStatus", StringComparison.Ordinal));

    internal static (string Kind, uint Id)? FindComparisonGameReference(string line, int column,
        string function, bool reviewed, IReadOnlyList<ClientFunctionAnnotation> annotations, ISet<string> returnedVariables,
        string? precedingCode = null)
    {
        if (TokenAt(0, column, line) is not { } token || !token.TryReadId(out uint id)) return null;
        var explicitKinds = annotations.Where(reference => reference.Id == id).Select(reference => reference.Kind)
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        var semantic = FindCppReferenceWithContext(token, reviewed, function, precedingCode);
        string? kind = semantic?.Kind ?? (explicitKinds.Length == 1 ? explicitKinds[0] : null);
        if (kind == null && id != 0 && IsActionIdResult(function) &&
            line.AsSpan(token.Word.Index + token.Word.Length).TrimStart() is [';', ..])
        {
            string prefix = line[..token.Word.Index];
            var assignment = ReturnValueAssignment.Match(prefix);
            if (ActionIdReturn.IsMatch(prefix) || assignment.Success && returnedVariables.Contains(assignment.Groups["name"].Value))
                kind = "Action";
        }
        return kind != null && IsCardReference(kind) ? (kind, id) : null;
    }

    internal static string PrecedingCppCode(int row, Func<int, string?> codeLine)
    {
        const int lookBehind = 6;
        return string.Concat(Enumerable.Range(Math.Max(0, row - lookBehind), Math.Min(row, lookBehind))
            .Select(index => codeLine(index) + "\n"));
    }

    internal static IEnumerable<string> NewCppIdComments(string? existing, IEnumerable<string> generated)
    {
        if (string.IsNullOrWhiteSpace(existing)) return generated;

        var notedIds = new HashSet<(string Kind, string Id)>();
        foreach (Match match in CommentGameIds.Matches(existing))
        {
            string kind = match.Groups["kind"].Value switch
            {
                "技能" => "Action",
                "状态" => "Status",
                "特性" => "Trait",
                "职业" => "ClassJob",
                var name => name
            };
            if (!ComparisonActionCards.HasIdAnnotation(kind)) continue;
            foreach (Capture id in match.Groups["id"].Captures)
                notedIds.Add((kind, id.Value));
        }

        var existingParts = existing.Split(" · ", StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return generated.Where(note =>
        {
            if (existingParts.Contains(note)) return false;
            var match = GeneratedCommentId.Match(note);
            return !match.Success || !notedIds.Contains((match.Groups["kind"].Value, match.Groups["id"].Value));
        });
    }

    internal static string[] ReadCppIdComments(string text, bool reviewed, string? function, string precedingCode,
        LocalGameSource? baseline, LocalGameSource? side, Dictionary<(string Kind, uint Id), string> labels,
        IEnumerable<ClientFunctionAnnotation>? annotations = null, IReadOnlyDictionary<string, string>? rowTypes = null,
        Dictionary<CppFieldLookup, CppFieldCard?>? fieldCards = null)
    {
        var references = CodeWords.Matches(text).Select(match => match.Groups["word"])
            .Where(word => word.Success && char.IsAsciiDigit(word.ValueSpan[0]))
            .Select(word => FindCppReferenceWithContext(new(0, text, word), reviewed, function, precedingCode))
            .OfType<(string Kind, uint Id)>()
            .Concat((annotations ?? []).Select(annotation => (annotation.Kind, annotation.Id)))
            .Where(reference => ComparisonActionCards.HasIdAnnotation(reference.Kind)).Distinct();
        var comments = references.Select(reference =>
        {
            if (!labels.TryGetValue(reference, out string? comment))
                labels[reference] = comment = ComparisonActionCards.FormatIdAnnotation(reference.Kind, reference.Id,
                    ComparisonActionCards.ReadLabel(baseline, side, reference.Kind, reference.Id));
            return comment;
        });
        if (rowTypes == null || side == null || !text.Contains("Read", StringComparison.Ordinal)) return comments.ToArray();
        return comments.Concat(FindCppFieldLookups(text, rowTypes).Distinct().Select(ReadField)
            .OfType<CppFieldCard>().Select(card => card.Title)).ToArray();

        CppFieldCard? ReadField(CppFieldLookup field)
        {
            if (fieldCards == null) return ReadCppFieldCard(side, field);
            if (!fieldCards.TryGetValue(field, out var card)) fieldCards[field] = card = ReadCppFieldCard(side, field);
            return card;
        }
    }

    private static (string Kind, uint Id)? FindCppReferenceWithContext(CodeToken token, bool reviewed, string? function,
        string? precedingCode)
    {
        if (FindCppReference(token, reviewed, function) is { } direct) return direct;
        if (string.IsNullOrEmpty(precedingCode)) return null;
        string context = precedingCode + token.Text;
        var extended = TokenAt(token.Line, precedingCode.Length + Math.Max(token.Column, token.Word.Index), context);
        return extended != null ? FindCppReference(extended, reviewed, function) : null;
    }

    internal static HashSet<string> FindReturnedVariables(IEnumerable<string> lines) => lines
        .SelectMany(line => ActionIdReturnedVariable.Matches(line.Split("//", 2)[0]).Select(match => match.Groups["name"].Value))
        .ToHashSet(StringComparer.Ordinal);

    private static bool IsFieldToken(CodeToken token, Match field) => field.Success &&
        (field.Groups["member"] is { Success: true } member ? member.Index == token.Word.Index :
            (token.Leaf == "ReadU8" || token.TryReadId(out _)) &&
            field.Index <= token.Word.Index && token.Word.Index < field.Index + field.Length);

    private static bool IsCategoryJobFlag(CodeToken token) =>
        IsFieldToken(token, CategoryJobFlag.Match(token.Text)) ||
        token.Leaf == "ReadClassJobCategoryFlag" && IsFollowingCall(token.Text, token.Word);

    private static CodeHelp? GetActionCostMemberHelp(CodeToken token)
    {
        if (!ActionCostMember.Matches(token.Text).Any(match => IsFieldToken(token, match))) return null;
        var (offset, column, description) = token.Leaf switch
        {
            "PrimaryCostType" => (0x2B, 32, "选择 GetActionCost 的计算分支。0 表示没有主要消耗。"),
            "PrimaryCostValue" => (0x0E, 33, "主要消耗的基础值。单位及计算方式由 PrimaryCostType 决定。"),
            _ => (0x1A, 48, "与动作关联的自身状态行 ID。启用状态修正时，角色已有此状态可以免除消耗。")
        };
        return new($"Action.{token.Leaf} · 0x{offset:X2}", new(description, [], ""), new("Action", Column: column));
    }

    private static bool IsFollowingCall(string text, Group word) =>
        text.AsSpan(word.Index + word.Length).TrimStart() is ['(', ..];

    private static bool TryCodeNumber(string text, out uint id)
    {
        bool parsed = CodeNumberRadixMenu.TryParse(text.TrimEnd('u', 'U', 'l', 'L').Replace("'", ""), out ulong value);
        id = (uint)value;
        return parsed && value <= uint.MaxValue;
    }

    private static (string Kind, uint Id)? FindCppReference(CodeToken token, bool reviewed, string? function)
    {
        if (!token.TryReadId(out uint id)) return null;
        (string Kind, uint Id)? reference = null;
        foreach (Match match in CodeWords.Matches(token.Text))
        {
            if (match.Groups["word"] is not { Success: true } call || call.Index >= token.Word.Index) continue;
            if (!TryLiteralArgument(token.Text, call, token.Word, out int argument, out var previousArgument)) continue;
            string name = Leaf(call.Value);
            if (argument == 1 && name is "ReadAction" or "ReadStatus" or "ReadTrait" or "ReadClassJob" or "ReadClassJobCategory")
                reference = (name[4..], id);
            if (argument == 1 && name is "ReadActionRow" or "ReadStatusRow" or "ReadTraitRow" or "ReadClassJobRow")
                reference = (name[4..^3], id);
            if (argument == 1 && call.Value.StartsWith("Component::Exd::ExdModule::", StringComparison.Ordinal) &&
                name is "GetActionRow" or "GetStatusRow" or "GetTraitRow" or "GetClassJobRow" or "GetClassJobCategoryRow")
                reference = (name[3..^3], id);
            if (argument == 1 && name is "GetActionRange" or "GetExtraParamForSummonAction" or "GetMaxCharges") reference = ("Action", id);
            if (argument == 2 && name is "GetCachedReplacementActionAvailability" or "LookupReplacementAction" or "ResolveActionByContentFlag17")
                reference = ("Action", id);
            if (argument == 2 && name is "HasReplacementStatus" or "HasReplacementTrait" or "CheckTraitRequirements")
                reference = (name == "HasReplacementStatus" ? "Status" : "Trait", id);
            bool instanceSyntax = token.Text.AsSpan(0, call.Index).TrimEnd().EndsWith("->", StringComparison.Ordinal) ||
                token.Text.AsSpan(0, call.Index).TrimEnd().EndsWith(".", StringComparison.Ordinal);
            if (reviewed && argument == 1 && name == "hasStatus") reference = ("Status", id);
            if ((name == "GetSpellIdForAction" && argument == 2 ||
                    name is "UseAction" or "UseActionLocation" or "GetActionStatus" or "IsActionOffCooldown" &&
                    argument == (instanceSyntax ? 2 : 3)) &&
                (previousArgument.SequenceEqual("ActionType::Action") ||
                    TryCodeNumber(previousArgument.ToString(), out uint actionType) && actionType == 1))
                reference = ("Action", id);
            foreach (var known in ClientCallArgument.Verified)
                if (argument == known.Position - (known.Instance && (instanceSyntax ||
                    known.Kind == "Permission" && call.Value == name) ? 1 : 0) &&
                    (known.Kind != "ActionParam" || !instanceSyntax) &&
                    (known.Matches(call.Value) || call.Value == Leaf(known.Symbol)))
                    reference = (known.Kind, id);
        }
        if (reference != null) return reference;
        if (id == 0) return null;
        if (IsLogMessageResult(function) && ActionIdReturn.IsMatch(token.Text[..token.Word.Index]) &&
            token.Text.AsSpan(token.Word.Index + token.Word.Length).TrimStart() is [';', ..])
            return ("LogMessage", id);
        var typed = TypedIdBeforeLiteral.Match(token.Text[..token.Word.Index]);
        if (!typed.Success || typed.Groups["operator"].Value == "=" &&
            token.Text.AsSpan(token.Word.Index + token.Word.Length).TrimStart() is not [';', ..]) return null;
        return typed.Groups["name"].Value.ToLowerInvariant() switch
        {
            "classjobid" => ("ClassJob", id),
            "statusid" => ("Status", id),
            "traitid" => ("Trait", id),
            "actionid" => IsActionOnlyParameter(function) || IsReviewedGaugeReplacement(function) ? ("Action", id) : null,
            "param_2" => !reviewed && IsReviewedGaugeReplacement(function) ? ("Action", id) : null,
            _ => reviewed ? ("Action", id) : null
        };
    }

    private static bool TryLiteralArgument(string text, Group name, Group number, out int argument,
        out ReadOnlySpan<char> previousArgument)
    {
        argument = 1;
        previousArgument = default;
        int start = name.Index + name.Length;
        while (start < number.Index && char.IsWhiteSpace(text[start])) start++;
        if (start >= number.Index || text[start] != '(') return false;
        int position = start + 1, depth = 0, argumentStart = position;
        var word = CodeWords.Match(text, position);
        for (; position < number.Index; position++)
        {
            if (word.Success && position == word.Index)
            {
                position += word.Length - 1;
                word = word.NextMatch();
                continue;
            }
            switch (text[position])
            {
                case '(': case '[': case '{': depth++; break;
                case ')': case ']': case '}': if (--depth < 0) return false; break;
                case ',' when depth == 0:
                    previousArgument = text.AsSpan(argumentStart, position - argumentStart).Trim();
                    argument++;
                    argumentStart = position + 1;
                    break;
            }
        }
        var literalPrefix = text.AsSpan(argumentStart, number.Index - argumentStart).Trim();
        return depth == 0 && (literalPrefix.IsEmpty || IntegralLiteralCast.IsMatch(literalPrefix)) &&
            text.AsSpan(number.Index + number.Length).TrimStart() is [',' or ')', ..];
    }

    private static ExeTableReference? CppTableLink(CodeToken token)
    {
        if (GetActionCostMemberHelp(token)?.Table is { } costField) return costField;
        if (IsFieldToken(token, ActionJobCategoryRead.Match(token.Text))) return new("Action", Column: 50);
        if (IsFieldToken(token, TraitJobCategoryRead.Match(token.Text))) return new("Trait", Column: 4);
        if (IsCategoryJobFlag(token)) return new("ClassJobCategory");
        if (JobLookupLimit.Match(token.Text).Groups["limit"] is { Success: true } limit && limit.Index == token.Word.Index)
            return new("ClassJob");
        if (!IsFollowingCall(token.Text, token.Word)) return null;
        if (token.Leaf == "GetActionParamValue")
        {
            var prefix = token.Text.AsSpan(0, token.Word.Index).TrimEnd();
            if (prefix.EndsWith("->", StringComparison.Ordinal) || prefix.EndsWith(".", StringComparison.Ordinal) ||
                token.Word.Value != "GetActionParamValue" &&
                !ClientCallArgument.Verified.Any(known => known.Kind == "ActionParam" && known.Matches(token.Word.Value)))
                return null;
        }
        string? sheet = token.Leaf switch
        {
            "ReadAction" => "Action",
            "ReadTrait" => "Trait",
            "GetActionParamValue" => "ActionParam",
            "GetItemRowById" => "Item",
            "ReadEventItemByActionId" => "EventItem",
            "ReadClassJob" => "ClassJob",
            "ReadReplaceAction" => "ReplaceAction",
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
        ComparisonActionCards.IsTableKind(kind);

    private static bool IsCardReference(string kind) =>
        ComparisonActionCards.HasIdAnnotation(kind);

    private IEnumerable<ClientFunctionAnnotation> CppGameReferencesOnLine(int line)
    {
        if (cppDocument is not { } document || (uint)line >= (uint)document.Lines.Count ||
            instructionReferences is not { } references) return [];
        return InstructionReferencesAt(document.GameReferenceAnchors(line)).Concat(document.LinkedGameReferences(line, references));
    }

    private ClientFunctionAnnotation? CppGameReference(CodeToken token)
    {
        token = SemanticToken(token);
        if (!token.TryReadId(out uint id) || cppDocument is not { } document || (uint)token.Line >= (uint)document.Lines.Count) return null;

        var function = CurrentCppFunctionName;
        var type = FindCppReferenceWithContext(token, document.IsReviewed, function,
            PrecedingCppCode(token.Line, CppEditor.CodeLine));
        // 人工稿可能先给临时变量赋值，再在多个分支汇合后返回。
        if (type == null && id != 0 && IsActionIdResult(function) &&
            token.Text.AsSpan(token.Word.Index + token.Word.Length).TrimStart() is [';', ..])
        {
            string prefix = token.Text[..token.Word.Index];
            var assignment = ReturnValueAssignment.Match(prefix);
            if (ActionIdReturn.IsMatch(prefix) || assignment.Success && document.ReturnsVariable(assignment.Groups["name"].Value))
                type = ("Action", id);
        }
        var explicitMatches = InstructionReferencesAt(document.GameReferenceAnchors(token.Line)).Where(reference => reference.Id == id);
        var matches = explicitMatches.DistinctBy(reference => reference.Kind).Take(2).ToArray();
        if (matches.Length == 1 && (type == null || matches[0].Kind == type.Value.Kind)) return matches[0];
        if (matches.Length == 0 && instructionReferences is { } references)
            matches = document.LinkedGameReferences(token.Line, references).Where(reference => reference.Id == id)
                .DistinctBy(reference => reference.Kind).Take(2).ToArray();
        if (type is not { } typed) return matches.Length == 1 ? matches[0] : null;
        return matches.FirstOrDefault(reference => reference.Kind == typed.Kind) ??
            new(document.Lines[token.Line].Rvas.FirstOrDefault(), typed.Kind, typed.Id);
    }

    private ExeTableReference? CppTableReference(CodeToken token)
    {
        var semantic = SemanticToken(token);
        if (GetCppFieldCard(semantic)?.Table is { } fieldTable) return fieldTable;
        if (CppTableLink(semantic) is { } table) return table;
        if (CppGameReference(token) is { } reference && IsNavigableReference(reference.Kind))
            return new(reference.Kind, reference.Id);
        return null;
    }

    private CppFieldCard? GetCppFieldCard(CodeToken token) => cppDocument is { } document &&
        FindCppFieldLookup(token.Text, token.Column, document.DisplayRowTypes) is { } field
        ? document.FieldCards.GetValueOrDefault(field) : null;

    private void CppTableLinkClicked(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || sender is not CppCodeEditor editor ||
            TokenAt(editor, e.GetPosition(editor.TextArea.TextView)) is not { } token) return;
        if (ClientTypeAt(token) is { } type)
        {
            e.Handled = true;
            CloseInstructionTooltip();
            ClientTypeRequested?.Invoke(type);
            return;
        }
        if (CppTableReference(token) is not { } target) return;
        e.Handled = true;
        CloseInstructionTooltip();
        TableNavigateRequested?.Invoke(this, target);
    }
}
