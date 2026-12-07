using System.Text.RegularExpressions;

namespace FFXIVPatchParser.Desktop;

internal sealed class CppRenameScope
{
    internal readonly record struct Target(string Name, bool IsFunctionDeclaration, bool IsLocal, bool IsCall);

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private const string Name = @"[A-Za-z_][A-Za-z_0-9]*";
    private const string Declarator =
        @"(?!(?:return|co_return|throw|goto|case|delete|else|using|typedef)\b)" +
        @"(?:(?:const|volatile|unsigned|signed|long|short|struct|class|enum)[ \t]+)*" +
        @"(?:" + Name + @"::)*" + Name + @"(?:[ \t]*<[^;{}()\r\n]+>)?" +
        @"(?:[ \t]*[*&][ \t*&]*(?:(?:const|volatile)[ \t]+)*|[ \t]+)" +
        @"(?<name>" + Name + @")";

    internal static readonly Regex Tokens = new(
        """//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|(?<!\w)'(?:\\.|[^'\\\r\n])*'|(?<identifier>\b[A-Za-z_][A-Za-z_0-9]*\b)""", Options);
    private static readonly Regex Identifier = new(@"\b" + Name + @"\b", Options);
    private static readonly Regex FunctionName = new(@"\b" + Name + @"(?=\s*\()", Options);
    private static readonly Regex Parameter = new(@"(?:\(|,)\s*" + Declarator + @"(?=\s*[,)=\[])", Options);
    private static readonly Regex Variable = new(
        @"(?:^|(?<=\{))[ \t]*(?:(?:for|if|while|switch)[ \t]*\([ \t]*)?" + Declarator + @"(?=[ \t]*(?:;|=(?!=)|\[))",
        Options | RegexOptions.Multiline);

    private readonly string code;
    private readonly Match? declaration;
    private readonly ILookup<string, Group> declarations;

    internal CppRenameScope(string text)
    {
        code = Tokens.Replace(text, match => match.Groups["identifier"].Success ? match.Value :
            Regex.Replace(match.Value, @"[^\r\n]", " "));
        int brace = code.IndexOf('{');
        string header = brace < 0 ? "" : code[..brace];
        declaration = FunctionName.Match(header);
        IEnumerable<Match> parameters = declaration.Success ? Parameter.Matches(header, declaration.Index + declaration.Length) : [];
        declarations = Variable.Matches(code, Math.Max(0, brace)).Cast<Match>().Concat(parameters)
            .Select(match => match.Groups["name"]).ToLookup(group => group.Value, StringComparer.Ordinal);
    }

    internal bool Contains(string name) => declarations.Contains(name);
    internal bool IsUnique(string name) => declarations[name].Count() == 1;

    internal Target? Find(int offset, bool includeEnd)
    {
        if ((uint)offset > (uint)code.Length) return null;
        int start = offset;
        while (start > 0 && IsIdentifierCharacter(code[start - 1])) start--;
        var name = Identifier.Match(code, start);
        if (!name.Success || name.Index != start || offset > name.Index + name.Length ||
            (!includeEnd && offset == name.Index + name.Length)) return null;
        bool function = declaration is { Success: true } && name.Index == declaration.Index;
        bool local = !function && Contains(name.Value) && IsUnqualified(code, name.Index);
        bool call = code.AsSpan(name.Index + name.Length).TrimStart().StartsWith("(");
        return new(name.Value, function, local, call);
    }

    internal static Target? Find(CppCodeEditor editor, int row, int column, bool includeEnd, out CppRenameScope? scope)
    {
        scope = null;
        if ((uint)row >= (uint)editor.Document.LineCount || column < 0) return null;
        var line = editor.Document.GetLineByNumber(row + 1);
        if (column > line.Length) return null;
        scope = new(editor.Text);
        return scope.Find(line.Offset + column, includeEnd);
    }

    internal static bool IsUnqualified(string text, int offset)
    {
        var prefix = text.AsSpan(0, offset).TrimEnd();
        return !prefix.EndsWith(".") && !prefix.EndsWith("->") && !prefix.EndsWith("::");
    }

    internal static string ApplyAliases(string text, IReadOnlyDictionary<string, string>? aliases)
    {
        if (aliases is not { Count: > 0 }) return text;
        var scope = new CppRenameScope(text);
        return Tokens.Replace(text, match =>
            match.Groups["identifier"].Success && aliases.TryGetValue(match.Value, out string? alias) &&
            scope.Find(match.Index, false) is { IsLocal: true } && scope.IsUnique(match.Value) ? alias : match.Value);
    }

    private static bool IsIdentifierCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';
}
