using System.Text.RegularExpressions;

namespace FFXIVPatchParser.Desktop;

internal static partial class ClientCppDiff
{
    internal readonly record struct Row(int Before, int After, bool Changed);
    internal readonly record struct Span(int Start, int Length);

    internal static Row[] Align(string[] before, string[] after, CancellationToken token)
    {
        var rows = new List<Row>(Math.Max(before.Length, after.Length));
        int left = 0, right = 0;
        foreach (var (a, b) in Match(before.Select(line => line.Trim()).ToArray(), after.Select(line => line.Trim()).ToArray(), token))
        {
            AppendChanges(a, b);
            rows.Add(new(left++, right++, false));
        }
        AppendChanges(before.Length, after.Length);
        return rows.ToArray();

        void AppendChanges(int leftEnd, int rightEnd)
        {
            while (left < leftEnd || right < rightEnd)
                rows.Add(new(left < leftEnd ? left++ : -1, right < rightEnd ? right++ : -1, true));
        }
    }

    internal static (Span[] Before, Span[] After) ChangedSpans(string before, string after)
    {
        var left = Words().Matches(before).ToArray();
        var right = Words().Matches(after).ToArray();
        var removed = new List<Span>();
        var inserted = new List<Span>();
        int i = 0, j = 0;
        foreach (var (a, b) in Match(left.Select(word => word.Value).ToArray(), right.Select(word => word.Value).ToArray(),
            default, maxCells: 65_536))
        {
            Add(removed, left, i, a);
            Add(inserted, right, j, b);
            i = a + 1;
            j = b + 1;
        }
        Add(removed, left, i, left.Length);
        Add(inserted, right, j, right.Length);
        return (removed.ToArray(), inserted.ToArray());

        static void Add(List<Span> spans, Match[] words, int start, int end)
        {
            if (start >= end) return;
            var last = words[end - 1];
            spans.Add(new(words[start].Index, last.Index + last.Length - words[start].Index));
        }
    }

    private static IEnumerable<(int Before, int After)> Match(string[] before, string[] after, CancellationToken token,
        int maxCells = 4_000_000)
    {
        int first = 0, leftEnd = before.Length, rightEnd = after.Length;
        while (first < leftEnd && first < rightEnd && before[first] == after[first])
        {
            yield return (first, first);
            first++;
        }
        while (first < leftEnd && first < rightEnd && before[leftEnd - 1] == after[rightEnd - 1])
        {
            leftEnd--;
            rightEnd--;
        }
        int leftCount = leftEnd - first, rightCount = rightEnd - first;
        if (leftCount != 0 && rightCount != 0)
        {
            // 只在改动区计算最长公共子序列。大函数使用保持顺序的有限窗口。
            if ((long)(leftCount + 1) * (rightCount + 1) <= maxCells)
            {
                var lengths = new int[leftCount + 1, rightCount + 1];
                for (int i = leftCount - 1; i >= 0; i--)
                {
                    token.ThrowIfCancellationRequested();
                    for (int j = rightCount - 1; j >= 0; j--)
                        lengths[i, j] = before[first + i] == after[first + j] ? 1 + lengths[i + 1, j + 1] :
                            Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
                }
                int a = 0, b = 0;
                while (a < leftCount && b < rightCount)
                {
                    if (before[first + a] == after[first + b]) yield return (first + a++, first + b++);
                    else if (lengths[a + 1, b] >= lengths[a, b + 1]) a++;
                    else b++;
                }
            }
            else
            {
                int a = first, b = first;
                while (a < leftEnd && b < rightEnd)
                {
                    token.ThrowIfCancellationRequested();
                    if (before[a] == after[b]) { yield return (a++, b++); continue; }
                    int left = Find(before, a, leftEnd, after[b]);
                    int right = Find(after, b, rightEnd, before[a]);
                    if (left >= 0 && (right < 0 || left - a <= right - b)) a = left;
                    else if (right >= 0) b = right;
                    else { a++; b++; }
                }
            }
        }
        for (int i = leftEnd, j = rightEnd; i < before.Length; i++, j++) yield return (i, j);

        static int Find(string[] lines, int start, int end, string value) =>
            Array.IndexOf(lines, value, start + 1, Math.Min(48, end - start - 1));
    }

    [GeneratedRegex(@"[\p{L}\p{N}_]+|\s+|[^\p{L}\p{N}_\s]", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
