namespace FFXIVPatchParser;

public static class BenchmarkTableDiff
{
    public static DiffResult Compare(SheetData? before, SheetData? after, CancellationToken token = default)
    {
        var pairs = AlignColumns(before, after, token);
        var columns = new List<ComparedColumn>();
        var positions = new List<(int Old, int New)>();
        foreach (var (left, right) in pairs)
        {
            token.ThrowIfCancellationRequested();
            var oldColumn = left >= 0 ? before!.Columns[left] : null;
            var newColumn = right >= 0 ? after!.Columns[right] : null;
            if (oldColumn != null && newColumn != null && CellPresentation.IsString(oldColumn) &&
                CellPresentation.IsString(newColumn) && IsCleared(before!, after!, left, right, token))
            {
                Add(left, -1, oldColumn, null);
                Add(-1, right, null, newColumn);
                columns[^1] = columns[^1] with { ClearedFromId = oldColumn.Id };
            }
            else Add(left, right, oldColumn, newColumn);
        }

        void Add(int left, int right, SheetColumn? oldColumn, SheetColumn? newColumn)
        {
            positions.Add((left, right));
            columns.Add(new(newColumn?.Id ?? oldColumn!.Id, oldColumn, newColumn));
        }

        var changes = new List<ChangedRow>();
        var hasColumnChanges = columns.Any(c => c.Before == null || c.After == null);
        var display = hasColumnChanges ? new List<ChangedRow>() : null;
        var unchanged = 0;
        var unmodifiedCells = new bool[columns.Count];
        foreach (var key in (before?.Rows.Keys ?? []).Union(after?.Rows.Keys ?? []).Order())
        {
            token.ThrowIfCancellationRequested();
            var oldRow = before?.Rows.GetValueOrDefault(key);
            var newRow = after?.Rows.GetValueOrDefault(key);
            bool[]? changed = null;
            for (var i = 0; i < positions.Count; i++)
            {
                var (left, right) = positions[i];
                if (oldRow != null && newRow != null && (left < 0 || right < 0 || oldRow[left].Canonical == newRow[right].Canonical)) continue;
                (changed ??= new bool[positions.Count])[i] = true;
            }
            var kind = oldRow == null ? "added" : newRow == null ? "removed" : changed == null ? "unchanged" : "modified";
            if (kind == "unchanged")
            {
                unchanged++;
                if (display == null) continue;
            }
            var row = new ChangedRow(key, kind,
                oldRow == null ? null : positions.Select(p => p.Old < 0 ? null : oldRow[p.Old]).ToArray(),
                newRow == null ? null : positions.Select(p => p.New < 0 ? null : newRow[p.New]).ToArray(),
                changed ?? unmodifiedCells);
            if (kind != "unchanged") changes.Add(row);
            display?.Add(row);
        }
        return new(columns, changes, unchanged) { ContextRows = display };
    }

    private static bool IsCleared(SheetData before, SheetData after, int left, int right, CancellationToken token)
    {
        var hadText = false;
        foreach (var (key, row) in after.Rows)
        {
            token.ThrowIfCancellationRequested();
            // SeString 的不可见控制载荷仍是数据，空文本必须同时没有载荷。
            if (row[right].Canonical is not ("" or "raw:")) return false;
            if (!hadText && before.Rows.TryGetValue(key, out var oldRow) && oldRow[left].Display.Length != 0) hadText = true;
        }
        return hadText;
    }

    private static List<(int Old, int New)> AlignColumns(SheetData? before, SheetData? after, CancellationToken token)
    {
        var oldCols = before?.Columns ?? [];
        var newCols = after?.Columns ?? [];
        if (oldCols.SequenceEqual(newCols)) return Enumerable.Range(0, oldCols.Count).Select(i => (i, i)).ToList();
        // EXH 的列号是序号。插入列时，按原有次序匹配类型、偏移和公共行的取值，避免后面的列整体错位。
        var keys = (before?.Rows.Keys ?? []).Where(k => after?.Rows.ContainsKey(k) == true).Order().ToArray();
        var sampleSize = Math.Min(keys.Length, 64);
        var sample = Enumerable.Range(0, sampleSize).Select(i => keys[(int)((long)i * keys.Length / sampleSize)]).ToArray();
        int[] Fingerprints(SheetData? data) => (data?.Columns ?? []).Select((_, i) =>
        {
            var hash = new HashCode();
            foreach (var key in sample) hash.Add(data!.Rows[key][i].Canonical, StringComparer.Ordinal);
            return hash.ToHashCode();
        }).ToArray();
        var oldNamed = oldCols.Select(c => c.Name != "Column" + c.Id).ToArray();
        var newNamed = newCols.Select(c => c.Name != "Column" + c.Id).ToArray();
        var oldHash = Fingerprints(before);
        var newHash = Fingerprints(after);
        var paths = new byte[oldCols.Count + 1, newCols.Count + 1];
        var previous = new int[newCols.Count + 1];
        var current = new int[newCols.Count + 1];
        for (var i = 1; i <= oldCols.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            for (var j = 1; j <= newCols.Count; j++)
            {
                var a = oldCols[i - 1];
                var b = newCols[j - 1];
                var bothNamed = oldNamed[i - 1] && newNamed[j - 1];
                var score = a.Type != b.Type || (bothNamed && a.Name != b.Name) ? -1 :
                    8 + (a.Offset.HasValue && a.Offset == b.Offset ? 3 : 0) + (bothNamed ? 24 : 0) +
                    (sample.Length > 0 && oldHash[i - 1] == newHash[j - 1] ? 16 : 0);
                var best = Math.Max(previous[j], current[j - 1]);
                if (score >= 0 && previous[j - 1] + score >= best)
                {
                    current[j] = previous[j - 1] + score;
                    paths[i, j] = 1;
                }
                else
                {
                    current[j] = best;
                    paths[i, j] = previous[j] > current[j - 1] ? (byte)2 : (byte)3;
                }
            }
            (current, previous) = (previous, current);
        }
        var pairs = new List<(int, int)>();
        var x = oldCols.Count;
        var y = newCols.Count;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && paths[x, y] == 1) pairs.Add((--x, --y));
            else if (y == 0 || (x > 0 && paths[x, y] == 2)) pairs.Add((--x, -1));
            else pairs.Add((-1, --y));
        }
        pairs.Reverse();
        return pairs;
    }
}
