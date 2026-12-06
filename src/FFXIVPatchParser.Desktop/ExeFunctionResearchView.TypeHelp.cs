namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    internal Func<string, ClientStructDefinition?> ResolveClientType { get; set; } = ClientStructCatalog.Find;

    internal event Action<ClientStructDefinition>? ClientTypeRequested;

    internal ClientStructDefinition? ClientTypeAtPoint(CppCodeEditor editor, System.Windows.Point point) =>
        TokenAt(editor, point) is { } token ? ClientTypeAt(token) : null;

    internal ClientStructDefinition? ClientTypeAtCaret(CppCodeEditor editor) =>
        TokenAtCaret(editor) is { } token ? ClientTypeAt(token) : null;

    internal (int Start, int Length, string Declaration, string Summary)? ClientTypeHelpAt(
        CppCodeEditor editor, System.Windows.Point? point = null)
    {
        var token = point is { } position ? TokenAt(editor, position) : TokenAtCaret(editor);
        if (token == null || token.Text[token.Column] == ':' || GetCppTypeHelp(token) is not { CanOpenType: true } help)
            return null;
        var (start, length) = CppTokenRange(editor, token);
        return length > 0 ? (start, length, help.Title, help.Doc.Summary) : null;
    }
    private ClientStructDefinition? ClientTypeAt(CodeToken token)
    {
        if (token.Name.Length == 0 || !char.IsLetter(token.Name[0]) && token.Name[0] != '_') return null;
        var (start, length) = token.HoverSpan;
        return ResolveClientType(token.Name[..(start - token.Word.Index + length)]);
    }

    private CodeHelp? GetCppTypeHelp(CodeToken token)
    {
        int offset = token.Column < 0 ? token.Name.Length - 1 : token.Column - token.Word.Index;
        if ((uint)offset >= (uint)token.Name.Length || token.Name[offset] == ':') return null;

        int start = token.Name.LastIndexOf(':', offset) + 1;
        int end = token.Name.IndexOf(':', offset);
        string qualifiedName = end < 0 ? token.Name : token.Name[..end];
        string name = qualifiedName[start..];
        var prefix = token.Text.AsSpan(0, token.Word.Index).TrimEnd();
        int kindStart = prefix.Length;
        while (kindStart > 0 && (char.IsLetterOrDigit(prefix[kindStart - 1]) || prefix[kindStart - 1] == '_'))
            kindStart--;
        var kind = prefix[kindStart..];
        var beforeKind = prefix[..kindStart].TrimEnd();
        bool scopedEnum = (kind is "class" or "struct") &&
            beforeKind.EndsWith("enum", StringComparison.Ordinal) &&
            (beforeKind.Length == 4 || !(char.IsLetterOrDigit(beforeKind[^5]) || beforeKind[^5] == '_'));

        string? declaration = end < 0 ? kind switch
        {
            "class" when scopedEnum => "enum class",
            "struct" when scopedEnum => "enum struct",
            "class" => "class",
            "struct" => "struct",
            "enum" => "enum",
            "union" => "union",
            _ => null
        } : null;
        string? summary = name switch
        {
            "ActionManager" => "客户端动作管理器。相关函数处理动作使用、目标校验、资源需求与冷却时间。",
            "Character" => "客户端角色对象类型。状态查询会从角色取得其状态管理器。",
            "GameObject" => "客户端场景对象类型。动作目标检查可接收这种对象。",
            "StatusManager" => "客户端状态管理器，用于查询对象身上的状态。",
            "ActionType" => "客户端动作类别。在部分动作入口中，它与动作 ID 一起用于解释要处理的动作。",
            "TargetCategory" => "动作系统用于目标分类的枚举，例如自身、友方和敌方。",
            "AtkResNode" => "客户端界面资源节点。界面时间轴相关函数通过节点访问其时间轴。",
            "AtkComponentNode" => "客户端界面组件节点。组件查询通过该节点取得关联组件。",
            "AtkComponentBase" => "客户端界面组件的基类型。",
            "ActionRow" => "反编译视图中用于表示 Action 表数据行的类型名。",
            "TraitRow" => "反编译视图中用于表示 Trait 表数据行的类型名。",
            "ClassJobCategoryRow" => "反编译视图中用于表示 ClassJobCategory 表数据行的类型名。",
            "BattleLog" => "客户端战斗日志。相关函数用 LogMessage 表中的模板格式化消息。",
            "AgentModule" => "客户端界面 Agent 的管理模块，可按内部编号取得相应的 Agent。",
            _ => null
        };

        if (ClientTypeAt(token) is { } definition)
            return new($"{definition.Kind.ToString().ToLowerInvariant()} {definition.QualifiedName}",
                new(definition.Description ?? summary ?? definition.QualifiedName, [], ""), IsType: true, CanOpenType: true);

        if (summary == null && declaration == null) return null;
        summary ??= declaration switch
        {
            "class" => "此处声明了一个 C++ 类。",
            "struct" => "此处声明了一个 C++ 结构体。",
            "enum" or "enum class" or "enum struct" => "此处声明了一个 C++ 枚举。",
            _ => "此处声明了一个 C++ 联合体。"
        };
        string title = declaration == null ? qualifiedName : declaration + " " + qualifiedName;
        return new(title, new(summary, [], ""), IsType: true);
    }
}
