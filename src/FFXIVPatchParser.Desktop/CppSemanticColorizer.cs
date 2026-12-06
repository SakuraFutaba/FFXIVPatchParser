using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Document;

namespace FFXIVPatchParser.Desktop;

internal static class CppSemanticColorizer
{
    internal static IHighlightingDefinition WithCatalogTypes(IHighlightingDefinition syntax)
    {
        // 紧跟成员访问、参数和声明规则，优先于普通变量和命名空间的词法推断。
        var rules = syntax.MainRuleSet.Rules;
        int index = rules.IndexOf(rules.First(rule => rule.Color?.Name == "Constant"));
        var names = ClientStructCatalog.Types
            .GroupBy(type => type.Name, StringComparer.Ordinal)
            .Where(group => group.All(type => type.Kind == group.First().Kind))
            .Select(group => group.First());
        foreach (var group in names.GroupBy(type => type.Kind == ClientStructKind.Enum ? "Enum" : "Type"))
        {
            string alternatives = string.Join("|", group.Select(type => Regex.Escape(type.Name)));
            rules.Insert(index++, new HighlightingRule
            {
                Color = syntax.GetNamedColor(group.Key),
                Regex = new Regex(@"\b(?:" + alternatives + @")\b", RegexOptions.CultureInvariant)
            });
        }
        return syntax;
    }
}

internal sealed class CppParameterColorizer : DocumentColorizingTransformer
{
    private sealed record Scope(TextAnchor Open, TextAnchor Close, HashSet<string> Names);
    private readonly List<Scope> scopes = [];
    private readonly HighlightingColor color;

    private static readonly Regex ParameterName = new(
        @"^\s*(?:(?:[\w:]+(?:\s*<[^<>,()]*>)?)[\s*&]+)+(?<name>[A-Za-z_]\w*)\s*(?:\[[^\]]*\]\s*)?(?:=[^,]*)?$",
        RegexOptions.CultureInvariant);
    private CppParameterColorizer(HighlightingColor color) => this.color = color;

    internal static CppParameterColorizer? Create(TextDocument document, CppBracketIndex brackets, IHighlightingDefinition syntax)
    {
        brackets.Ensure(document);
        var result = new CppParameterColorizer(syntax.GetNamedColor("Parameter"));
        string text = document.Text;
        for (int i = 0; i < brackets.Offsets.Count; i++)
        {
            int open = brackets.Offsets[i];
            if (text[open] != '{' || !brackets.Pairs.TryGetValue(open, out int close)) continue;
            int end = open - 1;
            while (end >= 0 && char.IsWhiteSpace(text[end])) end--;
            if (end < 0 || text[end] != ')' || !brackets.Pairs.TryGetValue(end, out int start)) continue;
            int nameEnd = start - 1;
            while (nameEnd >= 0 && char.IsWhiteSpace(text[nameEnd])) nameEnd--;
            int nameStart = nameEnd;
            while (nameStart >= 0 && (char.IsLetterOrDigit(text[nameStart]) || text[nameStart] == '_')) nameStart--;
            if (nameStart == nameEnd) continue;
            string function = text[(nameStart + 1)..(nameEnd + 1)];
            if (function is "if" or "for" or "while" or "switch" or "catch") continue;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string parameter in text[(start + 1)..end].Split(','))
            {
                var match = ParameterName.Match(parameter);
                if (match.Success) names.Add(match.Groups["name"].Value);
            }
            if (names.Count > 0)
                result.scopes.Add(new(document.CreateAnchor(open), document.CreateAnchor(close), names));
            i = brackets.Offsets.BinarySearch(close);
        }
        return result.scopes.Count == 0 ? null : result;
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (CurrentContext.TextView.GetService(typeof(IHighlighter)) is not IHighlighter highlighter) return;
        foreach (var scope in scopes)
        {
            if (scope.Open.IsDeleted || scope.Close.IsDeleted || line.Offset >= scope.Close.Offset) continue;
            if (scope.Open.Offset >= line.EndOffset) break;
            foreach (var section in highlighter.HighlightLine(line.LineNumber).Sections)
            {
                if (section.Color?.Name != "Variable" || section.Offset <= scope.Open.Offset || section.Offset >= scope.Close.Offset) continue;
                var document = CurrentContext.Document;
                if (!scope.Names.Contains(document.GetText(section.Offset, section.Length))) continue;
                int previous = section.Offset - 1;
                while (previous >= line.Offset && char.IsWhiteSpace(document.GetCharAt(previous))) previous--;
                if (previous > line.Offset && document.GetCharAt(previous) == ':' && document.GetCharAt(previous - 1) == ':') continue;
                ChangeLinePart(section.Offset, section.Offset + section.Length,
                    element => element.TextRunProperties.SetForegroundBrush(color.Foreground.GetBrush(CurrentContext)));
            }
        }
    }
}