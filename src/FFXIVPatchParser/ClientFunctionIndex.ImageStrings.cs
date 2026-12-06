using System.Buffers;
using System.Text;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    public sealed partial class ImageListing
    {
        private readonly Dictionary<uint, string> stringNames = [];
        private HashSet<string>? usedStringNames;

        internal string? GeneratedStringName(uint rva) => stringNames.GetValueOrDefault(rva);

        private static string DecodeDisplayString(ReadOnlySpan<byte> bytes) => "\"" + Encoding.UTF8.GetString(bytes)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

        private bool MergeStringPaddingRows(CancellationToken token)
        {
            var removed = new List<int>();
            for (int index = 0; index < spans.Count; index++)
            {
                var span = spans[index];
                int shift = removed.Count;
                if (span is { DataOffsets: { } offsets, Rva: uint start, Offset: int raw })
                {
                    var compact = new List<int>(offsets.Length);
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                        int position = offsets[i];
                        compact.Add(position);
                        if (i + 2 < offsets.Length && stringRows.TryGetValue(start + (uint)position, out int length) &&
                            offsets[i + 1] == position + length + 1 && CanMergePadding(start, raw, offsets[i + 1], offsets[i + 2]))
                            removed.Add(span.FirstRow + ++i);
                    }
                    if (compact.Count != offsets.Length)
                        span = span with { DataOffsets = compact.ToArray(), Rows = compact.Count };
                }
                if (shift != 0) span = span with { FirstRow = span.FirstRow - shift };
                spans[index] = span;
            }
            if (removed.Count == 0) return false;

            for (int i = 0; i < sectionDeclarations.Count; i++)
            {
                var (row, rva, section, end) = sectionDeclarations[i];
                sectionDeclarations[i] = (Rebase(row), rva, section, Rebase(end));
            }
            rawCount -= removed.Count;
            return true;

            int Rebase(int row)
            {
                int before = removed.BinarySearch(row);
                return row - (before < 0 ? ~before : before);
            }
        }

        private bool CanMergePadding(uint sectionStart, int raw, int start, int end)
        {
            int length = end - start;
            uint paddingRva = sectionStart + (uint)start;
            uint nextRva = sectionStart + (uint)end;
            int alignment = nextRva % 16 == 0 ? 16 : nextRva % 8 == 0 ? 8 : nextRva % 4 == 0 ? 4 : 2;
            if (length <= 0 || length >= alignment || nextRva % (uint)alignment != 0 ||
                !(stringRows.ContainsKey(nextRva) || pointerLocations.Contains(nextRva) || owner.signatureNames.ContainsKey(nextRva) ||
                    owner.FindImportSlot(nextRva) != null))
                return false;

            // 只把恰好通往下一对象对齐边界、且自身无符号和引用的短零段合并到上一行。
            return !owner.signatureNames.ContainsKey(paddingRva) && !pointerLocations.Contains(paddingRva) && owner.FindImportSlot(paddingRva) == null &&
                IncomingReferencesIn(paddingRva, length) == 0 && CountSites(jumpSites, paddingRva, length) == 0 &&
                owner.image.AsSpan(raw + start, length).IndexOfAnyExcept((byte)0) < 0;
        }

        private void AddStringName(uint rva, ReadOnlySpan<byte> utf8)
        {
            // 使用原文单词生成可读的 C++ 标识符；重复、截断或规范化碰撞按地址区分。
            Span<char> name = stackalloc char[64];
            int count = 1;
            name[0] = 'a';
            bool wordStart = true;
            while (!utf8.IsEmpty && count < name.Length - 1)
            {
                if (Rune.DecodeFromUtf8(utf8, out var rune, out int consumed) != OperationStatus.Done) break;
                utf8 = utf8[consumed..];
                if (!Rune.IsLetterOrDigit(rune))
                {
                    wordStart = true;
                    continue;
                }
                rune = wordStart ? Rune.ToUpperInvariant(rune) : Rune.ToLowerInvariant(rune);
                count += rune.EncodeToUtf16(name[count..]);
                wordStart = false;
            }
            if (count == 1) return;
            usedStringNames ??= owner.signatureNames.Values.SelectMany(names => names)
                .Concat(owner.Functions.Select(fn => fn.Name)).ToHashSet(StringComparer.Ordinal);
            string candidate = new(name[..count]);
            if (!usedStringNames.Add(candidate))
            {
                candidate += $"_{rva:X}";
                while (!usedStringNames.Add(candidate)) candidate += "_";
            }
            stringNames.Add(rva, candidate);
        }
    }
}
