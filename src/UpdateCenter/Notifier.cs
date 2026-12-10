using Microsoft.Toolkit.Uwp.Notifications;

namespace UpdateCenter;

public sealed class Notifier(SettingsStore settings, ILogger<Notifier> logger)
{
    private const int NamesShown = 3;

    public static string Key(PackageInfo package) => $"{package.Source}/{package.Id}@{package.Latest}";

    public static IReadOnlyList<PackageInfo> NewUpdates(IEnumerable<string> notified, IReadOnlyList<PackageInfo> updates)
    {
        var seen = notified.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return updates.Where(p => !seen.Contains(Key(p))).ToList();
    }

    public static string Names(IReadOnlyList<string> names) =>
        names.Count <= NamesShown
            ? JoinAnd(names)
            : $"{string.Join(", ", names.Take(NamesShown))} and {names.Count - NamesShown} more";

    public void NotifyUpdates(IReadOnlyList<PackageInfo> updates)
    {
        var current = settings.Current;
        var fresh = NewUpdates(current.NotifiedUpdates, updates);
        var keys = updates.Select(Key).Order(StringComparer.OrdinalIgnoreCase).ToList();
        // Trimmed to the updates still waiting, so an update that comes back later is announced again.
        if (!keys.SequenceEqual(current.NotifiedUpdates.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
        {
            settings.Update(s => s with { NotifiedUpdates = keys });
        }
        if (fresh.Count > 0)
        {
            Show($"{fresh.Count} update{(fresh.Count == 1 ? "" : "s")} available", Names(fresh.Select(p => p.Name).ToList()));
        }
    }

    public void NotifyRestartNeeded(PackageInfo package) =>
        Show($"Restart needed for {package.Name}", "Some files are replaced at the next restart. Open Update Center to finish now.");

    public void NotifyAppUpdateReady(string version) =>
        Show($"Update Center {version} is ready", "Restart Update Center from the tray icon or Settings → About to finish. It also finishes at the next start.");

    public void NotifyJobsFinished(IReadOnlyList<(string Name, string? From, string? To)> updated, IReadOnlyList<string> failed)
    {
        if (updated.Count > 0)
        {
            Show($"Updated automatically: {Names(updated.Select(u => u.Name).ToList())}",
                updated.Count == 1 && updated[0] is var (_, from, to) && from is not null && to is not null ? $"{from} → {to}" : null,
                failed.Count > 0 ? $"Failed: {Names(failed)}" : null);
        }
        else if (failed.Count > 0)
        {
            Show($"Automatic update failed: {Names(failed)}", "Open Update Center to see the output.");
        }
    }

    private void Show(string title, params string?[] lines)
    {
        if (!settings.Current.Notifications)
        {
            return;
        }
        try
        {
            var builder = new ToastContentBuilder().AddArgument("action", "open").AddText(title);
            foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
            {
                builder.AddText(line);
            }
            builder.Show();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not show the notification {Title}", title);
        }
    }

    private static string JoinAnd(IReadOnlyList<string> names) =>
        names.Count switch
        {
            0 => "",
            1 => names[0],
            _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
        };
}
