namespace UpdateCenter.Sources;

public static class TableParser
{
    public static IReadOnlyList<Dictionary<string, string>> Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(TextCleaner.LastSegment).ToList();
        var separator = lines.FindIndex(l => l.Length > 10 && l.Trim().All(c => c == '-'));
        if (separator < 1)
        {
            return [];
        }

        var header = lines[separator - 1];
        var columns = FindColumns(header);
        var rows = new List<Dictionary<string, string>>();
        foreach (var line in lines.Skip(separator + 1))
        {
            if (columns.Count < 2 || line.Length <= columns[1].Start)
            {
                continue;
            }

            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < columns.Count; i++)
            {
                var start = columns[i].Start;
                var end = i + 1 < columns.Count ? columns[i + 1].Start : int.MaxValue;
                row[columns[i].Name] = Slice(line, start, end);
            }
            rows.Add(row);
        }
        return rows;
    }

    private static readonly string[] MultiWordHeaders = ["Pin type", "Pinned version"];

    private static List<(string Name, int Start)> FindColumns(string header)
    {
        var columns = new List<(string Name, int Start)>();
        var i = 0;
        while (i < header.Length)
        {
            while (i < header.Length && header[i] == ' ')
            {
                i++;
            }
            var start = i;
            var multiWord = MultiWordHeaders.FirstOrDefault(h => string.CompareOrdinal(header, start, h, 0, h.Length) == 0);
            i = multiWord is not null ? start + multiWord.Length : header.IndexOf(' ', start) is var space and >= 0 ? space : header.Length;
            if (i > start)
            {
                columns.Add((header[start..i], start));
            }
        }
        return columns;
    }

    private static string Slice(string line, int start, int end)
    {
        if (start >= line.Length)
        {
            return "";
        }
        return line[start..Math.Min(end, line.Length)].Trim();
    }
}
