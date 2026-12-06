using System.Globalization;
using System.Text.RegularExpressions;
using Iced.Intel;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private const int SearchResultLimit = 1000;

    private enum ExeSearchKind { Signature, Text, Value }

    private sealed record ExeSearchOptions(ExeSearchKind Kind, string Query, bool CodeOnly, uint? StartRva, long? StartFileOffset,
        bool Upwards, bool MatchCase, bool Regex, bool IncludeAddresses);

    private sealed record ExeSearchHit(uint? Rva, long? FileOffset, string Section, string Preview, ulong ImageBase)
    {
        public string Address => Rva is uint rva ? (ImageBase + rva).ToString("X", CultureInfo.InvariantCulture) : "—";
        public string Offset => FileOffset is long offset ? $"0x{offset:X}" : "—";
    }

    private static IReadOnlyList<ExeSearchHit> SearchExecutable(ClientFunctionIndex index, ExeSearchOptions options,
        IReadOnlyDictionary<uint, string>? comments, IReadOnlyDictionary<uint, string>? aliases,
        IProgress<double> progress, CancellationToken token, IProgress<IReadOnlyList<ExeSearchHit>>? batches = null)
    {
        if (options.Kind == ExeSearchKind.Signature)
        {
            long? startOffset = options.StartFileOffset;
            if (startOffset == null && options.StartRva is uint selected && index.TryMapRvaToFileOffset(selected, out var offset))
                startOffset = offset;
            return index.FindBinaryPattern(options.Query, options.CodeOnly, SearchResultLimit + 1, token,
                startOffset, options.Upwards, progress)
                .Select(hit => new ExeSearchHit(hit.Rva, hit.FileOffset, hit.Section, hit.Bytes, index.ImageBase)).ToArray();
        }

        ulong number = 0;
        bool negative = false;
        Regex? regex = null;
        if (options.Kind == ExeSearchKind.Value)
        {
            negative = options.Query.StartsWith('-');
            if (!CodeNumberRadixMenu.TryParse(options.Query.AsSpan(negative ? 1 : 0), out number))
                throw new FormatException("请输入十进制、0x 十六进制或 0b 二进制整数。");
            if (negative) number = unchecked(0UL - number);
        }
        else if (options.Regex)
        {
            var flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            regex = new Regex(options.Query, flags, TimeSpan.FromMilliseconds(100));
        }

        var listing = index.BuildImageListing(token);
        string? ResolveAlias(uint address) => aliases?.GetValueOrDefault(address);
        Func<uint, string?>? resolveName = aliases == null ? null : ResolveAlias;
        int step = options.Upwards ? -1 : 1;
        int boundary = options.StartRva is uint startRva ? listing.FindRva(startRva) :
            options.StartFileOffset is long offsetStart ? listing.FindFileOffset(offsetStart) : -1;
        int start = boundary >= 0 ? boundary + step : options.Upwards ? listing.Count - 1 : 0;
        int length = options.Upwards ? start + 1 : listing.Count - start;
        int scanned = 0;
        int reported = 0;
        var result = new List<ExeSearchHit>();
        if (options.Kind == ExeSearchKind.Value)
        {
            if ((uint)start >= (uint)listing.Count) return result;
            var matches = new List<(int Position, ExeSearchHit Hit)>();
            if (!options.CodeOnly)
            {
                for (int i = 0; i < listing.Count; i++)
                {
                    var row = listing[i];
                    if (row.Section != "HEADER") break;
                    if (options.Upwards ? i > start : i < start) continue;
                    int separator = row.Text.IndexOf(" = ", StringComparison.Ordinal);
                    if (separator < 0 || !row.Text.StartsWith("uint", StringComparison.Ordinal)) continue;
                    var fieldValue = row.Text.AsSpan(separator + 3);
                    int end = fieldValue.IndexOf(' ');
                    if (end >= 0) fieldValue = fieldValue[..end];
                    if (CodeNumberRadixMenu.TryParse(fieldValue, out var dataValue) && dataValue == number)
                        matches.Add((i, new(row.Rva, row.FileOffset, row.Section, row.Text, index.ImageBase)));
                }
            }
            int instructionHits = 0;
            foreach (var (position, instructionRva, offset, instruction) in listing.EnumerateInstructions(start, options.Upwards, token))
            {
                if ((scanned++ & 0xFFFF) == 0) progress.Report((double)(Math.Abs(position - start) + 1) / length);
                if (!MatchesNumber(instruction, value: number, negative, options.IncludeAddresses, index.ImageBase)) continue;
                var row = listing[position];
                string formatted = string.Concat(index.FormatInstruction(row.Instruction!).Select(part => part.Text));
                matches.Add((position, new(instructionRva, offset, row.Section, formatted, index.ImageBase)));
                if (++instructionHits > SearchResultLimit) break;
            }
            token.ThrowIfCancellationRequested();
            return matches.OrderBy(match => step * match.Position).Take(SearchResultLimit + 1).Select(match => match.Hit).ToArray();
        }
        for (int i = start; (uint)i < (uint)listing.Count; i += step)
        {
            if ((scanned++ & 0xFFFF) == 0)
            {
                token.ThrowIfCancellationRequested();
                ReportMatches();
                progress.Report((double)scanned / length);
            }
            var row = listing[i];
            if (row.IsRichColumnHeader || row.FunctionDeclaration != null) continue;
            var instruction = row.Instruction;
            if (options.CodeOnly && instruction == null && (row.Rva is not uint code || !index.IsExecutableRva(code))) continue;
            string? match = null;
            if (row.Rva is uint location && comments?.GetValueOrDefault(location) is { } comment && MatchesText(comment))
                match = comment;
            else if (row.Rva is uint address && (ResolveAlias(address) ?? index.FindVerifiedSymbolName(address)) is { } symbol && MatchesText(symbol))
                match = symbol;
            else if (instruction != null)
            {
                string formatted = string.Concat(index.FormatInstruction(instruction, resolveName: resolveName,
                    operandColumn: ClientFunctionIndex.DefaultInstructionOperandColumn).Select(part => part.Text));
                if (MatchesText(formatted)) match = formatted;
            }
            else if (MatchesText(row.Text)) match = row.Text;

            if (match == null) continue;
            result.Add(new(row.Rva, row.FileOffset, row.Section, match, index.ImageBase));
            if (reported == 0 || result.Count - reported >= 32) ReportMatches();
            if (result.Count > SearchResultLimit) break;
        }
        token.ThrowIfCancellationRequested();
        return result;

        void ReportMatches()
        {
            if (batches == null || reported == result.Count) return;
            reported = result.Count;
            batches.Report(result.ToArray());
        }

        bool MatchesText(string text) => regex?.IsMatch(text) ?? text.Contains(options.Query,
            options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesNumber(Instruction instruction, ulong value, bool negative, bool includeAddresses, ulong imageBase)
    {
        for (int i = 0; i < instruction.OpCount; i++)
        {
            var kind = instruction.GetOpKind(i);
            if (kind is >= OpKind.Immediate8 and <= OpKind.Immediate32to64)
            {
                ulong immediate = instruction.GetImmediate(i);
                if (negative) immediate = kind switch
                {
                    OpKind.Immediate8 or OpKind.Immediate8_2nd => unchecked((ulong)(long)(sbyte)immediate),
                    OpKind.Immediate16 or OpKind.Immediate8to16 => unchecked((ulong)(long)(short)immediate),
                    OpKind.Immediate32 or OpKind.Immediate8to32 => unchecked((ulong)(long)(int)immediate),
                    _ => immediate
                };
                if (immediate == value) return true;
            }
            if (!includeAddresses) continue;
            if (kind == OpKind.Memory && instruction.MemoryDisplSize != 0 &&
                (instruction.MemoryDisplacement64 == value || instruction.IsIPRelativeMemoryOperand &&
                    imageBase + instruction.IPRelativeMemoryAddress == value)) return true;
        }
        return includeAddresses && instruction.Op0Kind is OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64 &&
            (instruction.NearBranchTarget == value || imageBase + instruction.NearBranchTarget == value);
    }
}
