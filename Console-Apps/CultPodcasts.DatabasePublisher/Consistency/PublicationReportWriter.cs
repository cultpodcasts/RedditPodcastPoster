using Spectre.Console;

namespace CultPodcasts.DatabasePublisher.Consistency;

/// <summary>Prints the publication report: what was (or would be) written per kind and what happens to existing files.</summary>
public static class PublicationReportWriter
{
    private const int ListLimit = 50;

    public static void Write(PublicationReport report)
    {
        var plan = report.Plan;
        AnsiConsole.MarkupLine(report.Applied ? "[bold]Publication summary[/]" : "[bold]Publication plan (nothing was changed)[/]");
        foreach (var kind in Enum.GetValues<PublicKind>())
        {
            AnsiConsole.MarkupLine($"  {kind}: {plan.Files.Count(f => f.Item.Kind == kind)} file(s)");
        }

        var created = plan.Files.Count(f => f.Mode == WriteMode.Create);
        var moved = plan.Moves.Count;
        AnsiConsole.MarkupLine(
            $"[bold]Output folder[/]: {plan.BaselineFileCount} existing file(s); " +
            $"{plan.Files.Count - created - moved} overwritten, {moved} moved, {plan.Deletions.Count} deleted, " +
            $"{created} created.");

        WriteList("Moved, then overwritten (git pairs old and new by content similarity, with no guarantee)", plan.Moves.Select(MoveLine), "yellow");
        WriteList(
            "Deleted (explained or accepted)",
            plan.Deletions.Select(r => r.Describe() + (r.Accepted ? " [accepted]" : "")),
            "yellow");
        WriteList(
            "Created",
            plan.Files.Where(f => f.Mode == WriteMode.Create).Select(f => $"{f.Item.Kind}: '{f.Item.FileKey}.json'"),
            "green");
        WriteList(
            "UNEXPLAINED - would disappear",
            plan.Unexplained.Select(r => r.Describe()),
            "red",
            limit: int.MaxValue);
        WriteList(
            "--accept-removal values that matched no unexplained removal",
            plan.UnusedAcceptances,
            "red",
            limit: int.MaxValue);

        if (plan.Unexplained.Count > 0)
        {
            AnsiConsole.MarkupLine(
                "[red]Check each file above. To accept one, run again with --accept-removal <file key or id>.[/]");
        }

        if (report.Applied)
        {
            WriteVanishedChildren(report);
        }

        if (report.MigrationsFile is not null)
        {
            AnsiConsole.MarkupLineInterpolated($"Migration manifest written to {report.MigrationsFile}");
        }

        AnsiConsole.MarkupLine(report.Applied
            ? "[green]Finished publishing public database.[/]"
            : "[red]Nothing was written, moved or deleted.[/]");
    }

    /// <summary>
    /// Children that left a still-published file are removed or deleted in Cosmos (the source of truth) and never
    /// block the run; their ids and the per-file counts are printed so that a bulk loss is visible.
    /// </summary>
    private static void WriteVanishedChildren(PublicationReport report)
    {
        if (report.VanishedChildren.Count == 0 && report.ChildCounts.Count == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine(
            $"[yellow]{report.VanishedChildren.Select(v => v.ChildId).Distinct().Count()} episode(s) or report(s) are " +
            "no longer published (removed or deleted in Cosmos) and were dropped from files that are still published " +
            "(information only, nothing was blocked).[/]");
        WriteList(
            "Child count per file that changed (before -> after)",
            report.ChildCounts.Select(c => $"'{c.FileKey}.json': {c.Before} -> {c.After}"),
            "yellow",
            limit: int.MaxValue);
        WriteList(
            "Vanished children",
            report.VanishedChildren.Select(v => $"'{v.FileKey}.json': {v.ChildId}"),
            "yellow",
            limit: int.MaxValue);
    }

    private static string MoveLine(FileRemoval removal) =>
        $"'{removal.FileKey}.json' -> '{removal.MoveTo}.json' ({removal.Reason}, id {removal.Id})";

    private static void WriteList(string heading, IEnumerable<string> lines, string colour, int limit = ListLimit)
    {
        var all = lines.ToList();
        if (all.Count == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine($"[{colour}]{Markup.Escape(heading)} ({all.Count}):[/]");
        foreach (var line in all.Take(limit))
        {
            AnsiConsole.MarkupLine($"  [{colour}]{Markup.Escape(line)}[/]");
        }

        if (all.Count > limit)
        {
            AnsiConsole.MarkupLine($"  [grey]... and {all.Count - limit} more[/]");
        }
    }
}
