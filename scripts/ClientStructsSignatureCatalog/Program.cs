using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

bool exportDocs = args.Length == 3 && args[2] == "--docs";
if (args.Length != 2 && !exportDocs)
{
    Console.Error.WriteLine("用法：dotnet run --project scripts/ClientStructsSignatureCatalog -- <上游 Git 工作区> <输出 JSON> [--docs]");
    return 1;
}

var repository = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
var commit = Git("rev-parse", "HEAD").Trim();
if (Git("status", "--porcelain", "--untracked-files=no", "--", "FFXIVClientStructs", "LICENSE").Length != 0)
    throw new InvalidDataException("上游源码或许可证存在本地改动，无法准确标注来源提交。");

var files = Git("ls-files", "-z", "--", "FFXIVClientStructs/*.cs").Split('\0', StringSplitOptions.RemoveEmptyEntries);
var entries = new List<(Entry Entry, string? Parameters)>();
var docs = new List<DocumentationEntry>();
foreach (var file in files.Order(StringComparer.Ordinal))
{
    var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repository, file)), path: file);
    if (exportDocs)
    {
        docs.AddRange(ReadDocumentation(tree.GetRoot(), file));
        continue;
    }
    foreach (var attribute in tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>())
    {
        var attributeName = attribute.Name.GetLastToken().ValueText;
        if (attributeName.EndsWith("Attribute", StringComparison.Ordinal))
            attributeName = attributeName[..^"Attribute".Length];
        var kind = attributeName switch
        {
            "MemberFunction" => "Function",
            "StaticAddress" => "StaticAddress",
            "VirtualTable" => "VirtualTable",
            _ => null
        };
        if (kind is null)
            continue;

        var declaration = attribute.Parent?.Parent;
        var line = attribute.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var arguments = attribute.ArgumentList?.Arguments ?? default;
        var name = string.Join(".", attribute.Ancestors().Reverse().Select(node => node switch
        {
            BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
            TypeDeclarationSyntax type => type.Identifier.ValueText,
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            _ => null
        }).OfType<string>());
        if (name.StartsWith("FFXIVClientStructs.", StringComparison.Ordinal))
            name = name["FFXIVClientStructs.".Length..];
        if (kind == "VirtualTable" && declaration is StructDeclarationSyntax)
            name += ".VirtualTable";
        else if (declaration is not MethodDeclarationSyntax || kind == "VirtualTable")
            throw new InvalidDataException($"{file}:{line} 的签名声明类型未知。");
        if (arguments.Count == 0 || arguments[0].Expression is not LiteralExpressionSyntax patternLiteral)
            throw new InvalidDataException($"{file}:{line} 的签名不是字面量。");
        var pattern = patternLiteral.Token.ValueText;
        if (!Regex.IsMatch(pattern, @"\A(?:[0-9A-F]{2}|\?\?)(?: (?:[0-9A-F]{2}|\?\?))*\z"))
            throw new InvalidDataException($"{file}:{line} 的签名包含无效字节。");

        int[] offsets = [];
        var isPointer = false;
        for (var i = 1; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var parameter = argument.NameColon?.Name.Identifier.ValueText;
            if (parameter is "relativeFollowOffset" or "relativeFollowOffsets" || (parameter is null && i == 1))
                offsets = ReadOffsets(argument.Expression);
            else if (kind == "StaticAddress" && (parameter is "isPointer" || (parameter is null && i == 2)))
                isPointer = argument.Expression is LiteralExpressionSyntax { Token.Value: bool value }
                    ? value : throw new InvalidDataException($"{file}:{line} 的 isPointer 未知。");
            else if (!(kind == "VirtualTable" && (parameter is "functionCount" || (parameter is null && i == 2))))
                throw new InvalidDataException($"{file}:{line} 的参数未知：{argument}");
        }
        // 与上游 SignatureInfo.GetRelCallAndJumpAdjustedOffset 一致。
        if (offsets.Length == 0 && (pattern.StartsWith("E8", StringComparison.Ordinal) || pattern.StartsWith("E9", StringComparison.Ordinal)))
            offsets = [1];
        var parameters = (declaration as MethodDeclarationSyntax)?.ParameterList.Parameters.Select(p => p.Type!.ToString());
        entries.Add((new(name, kind, pattern, offsets, isPointer, file, line),
            parameters is null ? null : "(" + string.Join(", ", parameters) + ")"));
    }
}

if (exportDocs)
{
    File.WriteAllText(output, JsonSerializer.Serialize(new { Commit = commit, Entries = docs }));
    Console.WriteLine($"C# 文档声明：{docs.Count}");
    return 0;
}

if (entries.Count == 0)
    throw new InvalidDataException("未找到签名声明。");
var rows = entries.GroupBy(x => x.Entry.Name, StringComparer.Ordinal)
    .SelectMany(group => group.Count() == 1 ? group.Select(x => x.Entry)
        : group.Select(x => x.Entry with { Name = x.Entry.Name + x.Parameters }))
    .OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
if (rows.DistinctBy(x => x.Name).Count() != rows.Length)
    throw new InvalidDataException("存在重名声明，需要核对重载。");
var license = File.ReadAllText(Path.Combine(repository, "LICENSE")).ReplaceLineEndings("\n").TrimEnd();
var json = new StringBuilder();
json.Append("{\n  \"Commit\": ").Append(JsonSerializer.Serialize(commit))
    .Append(",\n  \"Repository\": \"https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs\"")
    .Append(",\n  \"License\": ").Append(JsonSerializer.Serialize(license))
    .Append(",\n  \"Signatures\": [\n")
    .AppendJoin(",\n", rows.Select(row => "    " + JsonSerializer.Serialize(row))).Append("\n  ]\n}\n");
File.WriteAllText(output, json.ToString());
foreach (var group in rows.GroupBy(x => x.Kind))
    Console.WriteLine($"{group.Key}: {group.Count()}");
return 0;

static int[] ReadOffsets(ExpressionSyntax expression)
{
    if (expression is CollectionExpressionSyntax collection)
        return collection.Elements.Select(e => ParseOffset(((ExpressionElementSyntax)e).Expression)).ToArray();
    return [ParseOffset(expression)];
}

static int ParseOffset(ExpressionSyntax expression)
{
    if (expression is LiteralExpressionSyntax { Token.Value: int value } && value is >= 0 and <= ushort.MaxValue)
        return value;
    throw new InvalidDataException($"未知的相对位移：{expression}");
}

static IEnumerable<DocumentationEntry> ReadDocumentation(SyntaxNode root, string file)
{
    foreach (var declaration in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
    {
        var documentation = declaration.GetLeadingTrivia().Select(trivia => trivia.GetStructure())
            .OfType<DocumentationCommentTriviaSyntax>().LastOrDefault();
        bool type = declaration is BaseTypeDeclarationSyntax;
        if (!type && documentation == null) continue;
        var owners = declaration.Ancestors().Reverse().Select(node => node switch
        {
            BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
            BaseTypeDeclarationSyntax enclosing => enclosing.Identifier.ValueText,
            _ => null
        }).OfType<string>().ToArray();
        var prefix = string.Join(".", owners);
        if (prefix.StartsWith("FFXIVClientStructs.", StringComparison.Ordinal))
            prefix = prefix["FFXIVClientStructs.".Length..];
        if (prefix.StartsWith("FFXIV.", StringComparison.Ordinal)) prefix = prefix["FFXIV.".Length..];
        string[] names = declaration switch
        {
            BaseTypeDeclarationSyntax value => [value.Identifier.ValueText],
            FieldDeclarationSyntax field => field.Declaration.Variables.Select(value => value.Identifier.ValueText).ToArray(),
            PropertyDeclarationSyntax property => [property.Identifier.ValueText],
            MethodDeclarationSyntax method => [method.Identifier.ValueText],
            EnumMemberDeclarationSyntax member => [member.Identifier.ValueText],
            _ => Array.Empty<string>()
        };
        string? summary = DocumentationText(documentation);
        var parameters = declaration is MethodDeclarationSyntax function
            ? function.ParameterList.Parameters.Select(parameter => parameter.Identifier.ValueText).ToArray() : null;
        foreach (string name in names)
            if (type || summary != null)
                yield return new(prefix + "." + name, type, summary, file,
                    declaration.GetLocation().GetLineSpan().StartLinePosition.Line + 1, parameters);
    }
}

static string? DocumentationText(DocumentationCommentTriviaSyntax? documentation)
{
    if (documentation == null) return null;
    var text = string.Join(" ", documentation.Content.OfType<XmlElementSyntax>()
        .Where(element => element.StartTag.Name.LocalName.ValueText is "summary" or "remarks" or "returns")
        .Select(element => string.Concat(element.Content.Select(PlainText))));
    text = Regex.Replace(text, @"\s+", " ").Trim();
    return text.Length == 0 ? null : text;

    static string PlainText(XmlNodeSyntax node) => node switch
    {
        XmlTextSyntax text => string.Concat(text.TextTokens.Select(token => token.ValueText)),
        XmlElementSyntax element => string.Concat(element.Content.Select(PlainText)),
        XmlEmptyElementSyntax element => string.Join(" ", element.Attributes.Select(attribute => attribute switch
        {
            XmlCrefAttributeSyntax reference => reference.Cref.ToString(),
            XmlNameAttributeSyntax name => name.Identifier.ToString(),
            XmlTextAttributeSyntax text => string.Concat(text.TextTokens.Select(token => token.ValueText)),
            _ => ""
        })),
        _ => ""
    };
}

string Git(params string[] arguments)
{
    var info = new ProcessStartInfo("git") { WorkingDirectory = repository, RedirectStandardOutput = true };
    foreach (var argument in arguments)
        info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidDataException($"Git 读取失败：{string.Join(' ', arguments)}");
    return text;
}

record Entry(string Name, string Kind, string Pattern, int[] Offsets, bool IsPointer, string Source, int Line);
record DocumentationEntry(string Name, bool IsType, string? Summary, string File, int Line, string[]? Parameters);
