using System.Buffers.Binary;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private sealed record DecompilerPrototype(uint Rva, string ReturnType, IReadOnlyList<ClientStructParameter> Params);
    private sealed record DecompilerDataType(uint Rva, string Type);
    private sealed record DecompilerTypes(ClientStructDefinition[] Types, DecompilerPrototype[] Prototypes, DecompilerDataType[] Data);
    private sealed record DecompilerContext(byte[] Manifest, IReadOnlyDictionary<uint, string> GetterNames);

    private DecompilerContext BuildDecompilerContext(LocalGameSource? game, IReadOnlySet<uint> references,
        bool includeNativeTypes, CancellationToken token)
    {
        var excel = ReadGameExcelTypes(game, token);
        var types = excel.Concat(ClientStructCatalog.Types).DistinctBy(type => type.QualifiedName)
            .ToDictionary(type => type.QualifiedName, StringComparer.Ordinal);
        var prototypes = new Dictionary<uint, DecompilerPrototype>();
        var data = new Dictionary<uint, DecompilerDataType>();
        var getterNames = new Dictionary<uint, string>();

        if (excel.FirstOrDefault(type => type.QualifiedName == "Component::Exd::SheetsEnum") is { } sheets)
        {
            foreach (var getter in excelGetters.Count > 0 ? ExcelGetters : FindExcelGetters(SheetIds(sheets), token))
            {
                if (!references.Contains(getter.Rva)) continue;
                string rowType = $"Component::Exd::Sheets::{getter.Sheet}";
                string returnType = getter.Suffix switch
                {
                    "RowCount" => "uint32_t",
                    "SheetIndex" => "void*",
                    _ => types.ContainsKey(rowType) ? rowType + "*" : "void*"
                };
                ClientStructParameter[] parameters = getter.Suffix switch
                {
                    "RowCount" or "SheetIndex" => [],
                    "RowAndSubRowId" => [new("rowId", "uint32_t"), new("subRowId", "uint32_t")],
                    "RowIndex" => [new("index", "uint32_t")],
                    _ => [new("rowId", "uint32_t")]
                };
                prototypes.Add(getter.Rva, new(getter.Rva, returnType, parameters));
                getterNames.Add(getter.Rva, excelGetterNames.GetValueOrDefault(getter.Rva) ?? ExcelGetterName(getter));
            }
        }

        // 原生类型来自固定的 7.59 FFCS 声明。其他构建仅使用自身 EXH 的行类型。
        if (includeNativeTypes && Sha256 == "15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4")
        {
            foreach (var match in Signatures)
            {
                token.ThrowIfCancellationRequested();
                if (match.TargetRva is not uint rva) continue;
                var name = match.Name.Replace(".", "::", StringComparison.Ordinal).Replace("FFXIV::", "", StringComparison.Ordinal);
                int last = name.LastIndexOf("::", StringComparison.Ordinal);
                if (last < 0 || !types.TryGetValue(name[..last], out var owner)) continue;
                if (match.Kind == "VirtualTable")
                {
                    foreach (var method in owner.Methods)
                    {
                        if (method is not { Kind: ClientStructMethodKind.Virtual, VtableOffset: int offset, ReturnType: not null } || offset < 0 ||
                            !Map(rva + (uint)offset, false, out int fileOffset, out int bytes) || bytes < 8) continue;
                        ulong target = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(fileOffset, 8));
                        if (target < ImageBase || target - ImageBase > uint.MaxValue) continue;
                        uint targetRva = (uint)(target - ImageBase);
                        if (references.Contains(targetRva) && IsExecutableRva(targetRva) &&
                            !(FindVerifiedSymbolName(targetRva)?.EndsWith("purecall", StringComparison.OrdinalIgnoreCase) ?? false))
                            prototypes.TryAdd(targetRva, new(targetRva, method.ReturnType, method.Parameters));
                    }
                    continue;
                }
                if (!references.Contains(rva)) continue;
                var member = owner.Methods.FirstOrDefault(method => method.Name == name[(last + 2)..] && method.ReturnType != null);
                if (member?.ReturnType is not string result) continue;
                if (member.Kind == ClientStructMethodKind.StaticAddress)
                    data.TryAdd(rva, new(rva, result + (member.IsPointer ? "*" : "")));
                else if (IsExecutableRva(rva)) prototypes[rva] = new(rva, result, member.Parameters);
            }

            foreach (uint rva in references)
            {
                if (prototypes.ContainsKey(rva) || FindVerifiedSymbolName(rva) is not { } name) continue;
                if (ProjectPrototype(rva, name) is { } reviewed)
                {
                    prototypes.Add(rva, reviewed);
                    continue;
                }
                string? sheet = name.Split('.').Last() switch
                {
                    "ReadAction" or "ReadActionRow" => "Action",
                    "ReadTrait" => "Trait",
                    "ReadClassJob" => "ClassJob",
                    "ReadClassJobCategory" => "ClassJobCategory",
                    "GetItemRowById" => "Item",
                    "ReadEventItemByActionId" => "EventItem",
                    _ => null
                };
                string fullName = $"Component::Exd::Sheets::{sheet}";
                if (sheet != null && types.ContainsKey(fullName))
                    prototypes.Add(rva, new(rva, fullName + "*", [new("rowId", "uint32_t")]));
            }
        }

        // 只把本次引用到的类型及其依赖传入反编译器，类型目录仍可浏览全部声明。
        var selected = new Dictionary<string, ClientStructDefinition>(StringComparer.Ordinal);
        foreach (var prototype in prototypes.Values)
        {
            SelectType(prototype.ReturnType);
            foreach (var parameter in prototype.Params) SelectType(parameter.Type);
        }
        foreach (var item in data.Values) SelectType(item.Type);
        var manifest = new DecompilerTypes(selected.Values.OrderBy(type => type.QualifiedName, StringComparer.Ordinal).ToArray(),
            prototypes.Values.OrderBy(item => item.Rva).ToArray(), data.Values.OrderBy(item => item.Rva).ToArray());
        return new(JsonSerializer.SerializeToUtf8Bytes(manifest), getterNames);

        void SelectType(string raw)
        {
            string name = raw.TrimEnd(' ', '*', '&').Replace("const ", "", StringComparison.Ordinal);
            if (!types.TryGetValue(name, out var definition) || !selected.TryAdd(name, definition)) return;
            token.ThrowIfCancellationRequested();
            foreach (var field in definition.Fields)
            {
                SelectType(field.Type);
                if (field.ReturnType != null) SelectType(field.ReturnType);
                foreach (var parameter in field.Parameters) SelectType(parameter.Type);
            }
        }
    }

    private static DecompilerPrototype? ProjectPrototype(uint rva, string name)
    {
        const string player = "Client::Game::UI::PlayerState*";
        return name switch
        {
            "CheckTraitRequirements" => new(rva, "bool",
                [new("player", player), new("traitId", "uint32_t"), new("outTrait", "const Component::Exd::Sheets::Trait**"),
                    new("skipPvpGate", "bool"), new("level", "int32_t")]),
            "HasReplacementTrait" => new(rva, "uint8_t", [new("player", player), new("traitId", "int32_t")]),
            "HasReplacementStatus" => new(rva, "uint8_t", [new("player", player), new("statusId", "int32_t")]),
            "RedMageGauge.CheckReplacementCondition" => new(rva, "bool",
                [new("this", "Client::Game::Gauge::RedMageGauge*"), new("parameter", "int32_t"), new("targetActionId", "uint32_t")]),
            "JobGaugeManager.InitializeForClassJob" => new(rva, "void",
                [new("this", "Client::Game::JobGaugeManager*"), new("updateData", "uint8_t*")]),
            _ => null
        };
    }
}
