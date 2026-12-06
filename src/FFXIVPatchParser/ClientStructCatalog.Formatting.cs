using System.Text;

namespace FFXIVPatchParser;

public sealed partial class ClientStructDefinition
{
    private string? formattedCpp;

    public string FormatCpp() => formattedCpp ??= BuildCpp();

    private string BuildCpp()
    {
        var text = new StringBuilder();
        string kind = Kind switch
        {
            ClientStructKind.Union => "union",
            ClientStructKind.Enum => "enum class",
            _ => "struct"
        };
        text.Append("// ").Append(QualifiedName);
        if (Size is int size) text.Append(" · 大小 0x").Append(size.ToString("X")).Append(" 字节");
        else if (Kind != ClientStructKind.Enum) text.Append(" · 大小未记录");
        if (VtableSize is int vtableSize) text.Append(" · 虚表 0x").Append(vtableSize.ToString("X")).Append(" 字节");
        if (IsFlags) text.Append(" · 位标志");
        text.AppendLine();
        if (!string.IsNullOrWhiteSpace(Description)) text.Append("// ").AppendLine(OneLine(Description));
        if (IsPacked) text.AppendLine("#pragma pack(push, 1)");
        text.Append(kind).Append(' ').Append(Name);
        if (Kind == ClientStructKind.Enum && UnderlyingType is { } underlying)
            text.Append(" : ").Append(CppType(underlying));
        else if (Kind == ClientStructKind.Struct && Fields.Any(field => field.IsBase))
            text.Append(" : ").AppendJoin(", ", Fields.Where(field => field.IsBase).Select(field => "public " + CppType(field.Type)));
        text.AppendLine(" {");
        foreach (var member in Values)
        {
            text.Append("    ").Append(member.Name).Append(" = ").Append(member.Value).Append(",  // ");
            text.AppendLine(!string.IsNullOrWhiteSpace(member.Description) ? OneLine(member.Description) : $"值 {member.Value}");
        }
        foreach (var field in Fields) AppendField(text, field);
        if (Fields.Count > 0 && Methods.Count > 0) text.AppendLine();
        foreach (var method in Methods) AppendMethod(text, method);
        text.Append("};");
        if (IsPacked) text.AppendLine().Append("#pragma pack(pop)");
        return text.ToString();
    }

    private static void AppendField(StringBuilder text, ClientStructField field)
    {
        text.Append("    ");
        if (field.IsBase)
            text.Append("// 基类 ").Append(CppType(field.Type)).Append(" · ");
        else
        {
            if (field.ReturnType is { } returnType)
            {
                text.Append(CppType(returnType)).Append(" (").Append(field.Type).Append(" *").Append(field.Name);
                AppendCount(text, field.Count);
                text.Append(")(").AppendJoin(", ", field.Parameters.Select(ParameterDeclaration)).Append(')');
            }
            else
            {
                text.Append(CppType(field.Type)).Append(' ').Append(field.Name);
                AppendCount(text, field.Count);
            }
            text.Append(";  // ");
        }
        text.Append("+0x").Append(field.Offset.ToString("X"));
        if (field.Size is int size) text.Append(" · ").Append(size).Append(" 字节");
        if (field.IsString) text.Append(" · 字符串数组");
        if (!string.IsNullOrWhiteSpace(field.Description)) text.Append(" · ").Append(OneLine(field.Description));
        text.AppendLine();
        foreach (var bit in field.Bits)
        {
            int width = bit.Count ?? 1;
            text.Append("    // ").Append(bit.Name).Append(" · ").Append(CppType(bit.Type))
                .Append(" · 位 ").Append(bit.Offset);
            if (width > 1) text.Append('–').Append(bit.Offset + width - 1);
            if (!string.IsNullOrWhiteSpace(bit.Description)) text.Append(" · ").Append(OneLine(bit.Description));
            text.AppendLine();
        }
    }

    private static void AppendMethod(StringBuilder text, ClientStructMethod method)
    {
        string notes = method.Kind switch
        {
            ClientStructMethodKind.Virtual when method.VtableOffset is int offset => $"虚表 +0x{offset:X} · 槽 {offset / 8}",
            ClientStructMethodKind.Virtual => "虚函数",
            ClientStructMethodKind.Static => "静态成员函数",
            ClientStructMethodKind.StaticAddress when method.IsPointer => "静态地址 · 指针间接寻址",
            ClientStructMethodKind.StaticAddress => "静态地址",
            _ => "成员函数"
        };
        text.Append("    ");
        if (method.ReturnType == null)
            text.Append("// ").Append(method.Name).Append(" · 上游未记录原型 · ");
        else
        {
            text.Append(method.Kind switch
            {
                ClientStructMethodKind.Virtual => "virtual ",
                ClientStructMethodKind.Static or ClientStructMethodKind.StaticAddress => "static ",
                _ => ""
            }).Append(CppType(method.ReturnType));
            if (method.Kind == ClientStructMethodKind.StaticAddress && method.IsPointer) text.Append('*');
            text.Append(' ').Append(method.Name);
            if (method.Kind != ClientStructMethodKind.StaticAddress)
                text.Append('(').AppendJoin(", ", method.Parameters.Where(parameter => parameter.Name != "this")
                    .Select(ParameterDeclaration)).Append(')');
            text.Append(";  // ");
        }
        text.Append(notes);
        if (!string.IsNullOrWhiteSpace(method.Description)) text.Append(" · ").Append(OneLine(method.Description));
        text.AppendLine();
    }

    private static string ParameterDeclaration(ClientStructParameter parameter) =>
        string.IsNullOrEmpty(parameter.Name) ? CppType(parameter.Type) : CppType(parameter.Type) + " " + parameter.Name;

    private static void AppendCount(StringBuilder text, int? count)
    {
        if (count is int length) text.Append('[').Append(length).Append(']');
    }

    private static string CppType(string type) => type switch
    {
        "__int8" => "int8_t",
        "byte" or "unsigned __int8" => "uint8_t",
        "__int16" => "int16_t",
        "unsigned __int16" => "uint16_t",
        "__int32" => "int32_t",
        "unsigned __int32" => "uint32_t",
        "__int64" => "int64_t",
        "unsigned __int64" => "uint64_t",
        _ => type.StartsWith("byte*", StringComparison.Ordinal) ? "uint8_t" + type["byte".Length..] : type
    };

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();
}
