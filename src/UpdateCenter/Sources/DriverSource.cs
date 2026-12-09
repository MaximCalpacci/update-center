using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class DriverSource : IPackageSource
{
    public const string BiosId = "bios";

    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "Scripts", "drivers.ps1");

    private static readonly TimeSpan SearchTimeout = TimeSpan.FromMinutes(3);

    private IReadOnlyDictionary<string, SourceDetails> _details = new Dictionary<string, SourceDetails>();

    public string Name => "drivers";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var offers = SearchOffersAsync(ct);
        var result = await ProcessRunner.RunAsync(PowerShell("-List"), ct);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
        {
            throw new InvalidOperationException($"Listing drivers failed ({result.ExitCode}): {result.Error}");
        }

        var list = Parse(result.Output, await offers);
        _details = list.Details;
        return list.Packages;
    }

    private async Task<string> SearchOffersAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SearchTimeout);
        try
        {
            return (await ProcessRunner.RunAsync(PowerShell("-Offers"), timeout.Token)).Output;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return JsonSerializer.Serialize(new { searchError = $"the search took longer than {SearchTimeout.TotalMinutes:0} minutes" });
        }
    }

    public CommandSpec UpdateCommand(PackageInfo package) =>
        package.UpdateRef is { } updateId
            ? PowerShell("-Install", updateId)
            : throw new InvalidOperationException($"Windows Update offers no driver update for {package.Name}.");

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) => [];

    public CommandSpec InstallCommand(string id, string? version) =>
        throw new NotSupportedException("Drivers come from Windows Update, not from Update Center.");

    public CommandSpec UninstallCommand(PackageInfo package) =>
        throw new NotSupportedException("Drivers are not removed from Update Center.");

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) =>
        Task.FromResult(_details.GetValueOrDefault(package.Id) ?? SourceDetails.Empty);

    internal sealed record DriverList(IReadOnlyList<PackageInfo> Packages, IReadOnlyDictionary<string, SourceDetails> Details);

    private sealed record Device(string Id, string Name, string Class, string Provider, string Version, string? Date, string? Inf, string? HardwareId);

    private sealed record Offer(string UpdateId, string Title, string Version, string? Class, string? Model, string? Provider, string? HardwareId, string? Date);

    internal static DriverList Parse(string listJson, string offersJson)
    {
        using var document = JsonDocument.Parse(listJson);
        var root = document.RootElement;
        var board = root.TryGetProperty("board", out var b) && b.ValueKind == JsonValueKind.Object ? b : default;
        var boardMaker = Text(board, "manufacturer");
        var boardProduct = Text(board, "product");

        using var offersDocument = JsonDocument.Parse(string.IsNullOrWhiteSpace(offersJson) ? "{\"searchError\":\"no result\"}" : offersJson);
        var offersRoot = offersDocument.RootElement;
        var searchError = Text(offersRoot, "searchError");

        var devices = Items(root, "devices")
            .Select(d => new Device(
                Text(d, "deviceId") ?? "",
                Text(d, "deviceName") ?? "",
                Text(d, "deviceClass") ?? "",
                Text(d, "provider") ?? Text(d, "manufacturer") ?? "",
                Text(d, "version") ?? "",
                Text(d, "date"),
                Text(d, "inf"),
                Text(d, "hardwareId")))
            .Where(d => d.Id.Length > 0 && d.Name.Length > 0)
            .DistinctBy(d => (d.Name, d.Version, d.Inf))
            .ToList();

        var offers = Items(offersRoot, "offered")
            .Select(o => new Offer(
                Text(o, "updateId") ?? "",
                Text(o, "title") ?? "",
                TitleVersion().Match(Text(o, "title") ?? "") is { Success: true } m ? m.Groups[1].Value : "",
                Text(o, "driverClass"),
                Text(o, "model"),
                Text(o, "provider") ?? Text(o, "manufacturer"),
                Text(o, "hardwareId"),
                Text(o, "date")))
            .Where(o => o.UpdateId.Length > 0)
            .ToList();

        var packages = new List<PackageInfo>();
        var details = new Dictionary<string, SourceDetails>(StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var device in devices)
        {
            var offer = offers.FirstOrDefault(o => Matches(o, device));
            if (offer is not null)
            {
                matched.Add(offer.UpdateId);
            }
            packages.Add(new PackageInfo("drivers", device.Id, device.Name, device.Version,
                offer is null ? null : Latest(offer),
                offer is not null,
                UpdateRef: offer?.UpdateId));
            details[device.Id] = new SourceDetails(
                Describe(device.Class, device.Date, device.Inf, device.HardwareId, offer, searchError),
                device.Provider,
                VendorPage(device.Provider, boardMaker, boardProduct));
        }

        foreach (var offer in offers.Where(o => !matched.Contains(o.UpdateId)))
        {
            packages.Add(new PackageInfo("drivers", offer.UpdateId, offer.Model ?? offer.Title, "—", Latest(offer), true, UpdateRef: offer.UpdateId));
            details[offer.UpdateId] = new SourceDetails(
                Describe(offer.Class, null, null, offer.HardwareId, offer, null),
                offer.Provider,
                VendorPage(offer.Provider ?? "", boardMaker, boardProduct));
        }

        if (Text(board, "biosVersion") is { } biosVersion)
        {
            var name = boardProduct is null ? "BIOS" : $"BIOS ({BoardCode().Replace(boardProduct, "").Trim()})";
            packages.Add(new PackageInfo("drivers", BiosId, name, biosVersion, null, false));
            details[BiosId] = new SourceDetails(
                Lines($"Board: {boardMaker} {boardProduct}".Trim(), Fact("BIOS date", Text(board, "biosDate")),
                    "Update Center does not flash firmware. Use the board vendor's BIOS update tool."),
                boardMaker,
                BoardPage(boardMaker, boardProduct));
        }

        return new DriverList(packages, details);
    }

    public static string? ProtectedReason(PackageInfo package) =>
        package.Id == BiosId
            ? "Update the BIOS with the board vendor's tool."
            : "Roll drivers back in Device Manager.";

    private static bool Matches(Offer offer, Device device)
    {
        if (offer.HardwareId is { Length: > 0 } offered && device.HardwareId is { Length: > 0 } installed
            && (IsIdPrefix(offered, installed) || IsIdPrefix(installed, offered)))
        {
            return true;
        }
        return offer.Model is { Length: > 0 } model && string.Equals(model, device.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIdPrefix(string prefix, string id) =>
        id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (id.Length == prefix.Length || id[prefix.Length] == '&');

    private static string Latest(Offer offer) => offer.Version.Length > 0 ? offer.Version : offer.Date ?? "newer";

    private static string Describe(string? deviceClass, string? date, string? inf, string? hardwareId, Offer? offer, string? searchError) =>
        Lines(
            Fact("Class", deviceClass),
            Fact("Driver date", date),
            Fact("INF", inf),
            Fact("Hardware ID", hardwareId),
            offer is null ? null : Fact("Windows Update offers", $"{offer.Title}{(offer.Date is null ? "" : $" ({offer.Date})")}"),
            offer is null && searchError is null ? "Windows Update offers no newer driver. The vendor's site may have one." : null,
            searchError is null ? null : $"Windows Update could not be checked: {searchError}");

    internal static string VendorPage(string provider, string? boardMaker, string? boardProduct)
    {
        var name = provider.ToLowerInvariant();
        if (name.Contains("nvidia"))
        {
            return "https://www.nvidia.com/en-us/drivers/";
        }
        if (name.Contains("advanced micro devices") || name.StartsWith("amd"))
        {
            return "https://www.amd.com/en/support/download/drivers.html";
        }
        if (name.Contains("intel"))
        {
            return "https://www.intel.com/content/www/us/en/support/detect.html";
        }
        return BoardPage(boardMaker, boardProduct) ?? Search($"{provider} driver download");
    }

    internal static string? BoardPage(string? maker, string? product)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return null;
        }
        var model = BoardCode().Replace(product, "").Trim();
        if (maker?.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) == true || maker?.StartsWith("MSI", StringComparison.OrdinalIgnoreCase) == true)
        {
            return $"https://www.msi.com/Motherboard/{Uri.EscapeDataString(model.Replace(' ', '-'))}/support";
        }
        return Search($"{maker} {model} drivers support");
    }

    private static string Search(string query) => $"https://www.bing.com/search?q={Uri.EscapeDataString(query.Trim())}";

    private static string? Fact(string label, string? value) => string.IsNullOrWhiteSpace(value) ? null : $"{label}: {value}";

    private static string Lines(params string?[] lines) => string.Join('\n', lines.Where(l => l is not null));

    private static IEnumerable<JsonElement> Items(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Array => value.EnumerateArray().ToList(),
                JsonValueKind.Object => [value],
                _ => [],
            }
            : [];

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    private static CommandSpec PowerShell(params string[] arguments) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script, .. arguments]);

    [GeneratedRegex(@"(\d+(?:\.\d+){1,3})\s*$")]
    private static partial Regex TitleVersion();

    [GeneratedRegex(@"\s*\(MS-\w+\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BoardCode();
}
