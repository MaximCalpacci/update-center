using System.Text.Json;

namespace UpdateCenter.Sources;

public static class NpmRegistry
{
    public static async Task<IReadOnlyList<SearchHit>> SearchAsync(HttpClient http, string source, string query, CancellationToken ct)
    {
        using var response = await http.GetAsync($"https://registry.npmjs.org/-/v1/search?text={Uri.EscapeDataString(query)}&size=20", ct);
        response.EnsureSuccessStatusCode();
        return ParseSearch(source, await response.Content.ReadAsStringAsync(ct));
    }

    internal static IReadOnlyList<SearchHit> ParseSearch(string source, string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("objects").EnumerateArray()
            .Select(o => o.GetProperty("package"))
            .Select(p => new SearchHit(source, Json.Text(p, "name") ?? "", Json.Text(p, "name") ?? "", Json.Text(p, "version"), Json.Text(p, "description")))
            .Where(h => h.Id.Length > 0)
            .ToList();
    }
}

public static class NuGetSearch
{
    private static string? _searchUrl;

    public static async Task<IReadOnlyList<SearchHit>> SearchToolsAsync(HttpClient http, string query, CancellationToken ct)
    {
        _searchUrl ??= await ResolveAsync(http, ct);
        using var response = await http.GetAsync($"{_searchUrl}?q={Uri.EscapeDataString(query)}&packageType=DotnetTool&take=20&prerelease=false", ct);
        response.EnsureSuccessStatusCode();
        return ParseSearch(await response.Content.ReadAsStringAsync(ct));
    }

    private static async Task<string> ResolveAsync(HttpClient http, CancellationToken ct)
    {
        using var response = await http.GetAsync("https://api.nuget.org/v3/index.json", ct);
        response.EnsureSuccessStatusCode();
        return ParseIndex(await response.Content.ReadAsStringAsync(ct));
    }

    internal static string ParseIndex(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("resources").EnumerateArray()
            .Where(r => Json.Text(r, "@type") is { } type && type.StartsWith("SearchQueryService", StringComparison.Ordinal))
            .Select(r => Json.Text(r, "@id"))
            .OfType<string>()
            .First();
    }

    internal static IReadOnlyList<SearchHit> ParseSearch(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("data").EnumerateArray()
            .Select(p => new SearchHit("dotnet", Json.Text(p, "id") ?? "", Json.Text(p, "title") ?? Json.Text(p, "id") ?? "", Json.Text(p, "version"), Json.Text(p, "description")))
            .Where(h => h.Id.Length > 0)
            .ToList();
    }
}

internal static class Json
{
    public static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
