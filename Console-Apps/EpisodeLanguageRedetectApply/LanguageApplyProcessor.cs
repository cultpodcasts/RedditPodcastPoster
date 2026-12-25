using System.Globalization;
using System.Text.Json;
using EpisodeLanguageRedetectReport;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;

namespace EpisodeLanguageRedetectApply;

/// <summary>
/// #1966 (slice B of #1957): sets <c>Episode.Language</c> on reviewed episodes only. Three steps: make a plan from
/// the report's authoritative disagreements; dry-run the (possibly edited) plan, which prints its approval phrase;
/// apply it with that phrase and a backup. Each apply run records what it wrote, as the plan that undoes it. It never changes a podcast, its
/// default language or any other episode field.
/// </summary>
public class LanguageApplyProcessor(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    LanguageRedetectClassifier classifier,
    ICuratorEpisodeLanguageClient curator,
    TimeProvider timeProvider,
    ILogger<LanguageApplyProcessor> logger)
{
    public const int ExitOk = 0;
    public const int ExitRefused = 2;
    public const int ExitFailed = 3;
    public static readonly TimeSpan BackupAge = TimeSpan.FromHours(12);
    private const int MaxEpisodesRead = 5000;
    private const int DescriptionShown = 200;

    public async Task<int> Run(
        LanguageApplyRequest request, TextWriter output, CancellationToken cancellationToken = default)
    {
        var podcasts = Trimmed(request.Podcasts);
        var languages = Trimmed(request.Languages);
        if (podcasts.Length > 0 || languages.Length > 0)
        {
            return request.Apply
                ? Refuse(output, "--apply reads a reviewed plan file: make the plan first, then apply it.")
                : await MakePlan(request, podcasts, languages, output, cancellationToken);
        }

        if (!File.Exists(request.Plan))
        {
            return Refuse(output, $"No plan file at '{request.Plan}'.");
        }

        LanguagePlan plan;
        try
        {
            plan = LanguagePlan.FromJson(await File.ReadAllTextAsync(request.Plan, cancellationToken));
        }
        catch (JsonException e)
        {
            return Refuse(output, $"The plan file could not be read: {e.Message}");
        }

        if (Invalid(plan, request.MaxPerPodcast) is { } problem)
        {
            return Refuse(output, problem);
        }

        return request.Apply
            ? await Apply(request, plan, output, cancellationToken)
            : await DryRun(request, plan, output, cancellationToken);
    }

    private async Task<int> MakePlan(
        LanguageApplyRequest request, string[] names, string[] languages, TextWriter output,
        CancellationToken cancellationToken)
    {
        if (names.Length == 0 || languages.Length == 0)
        {
            return Refuse(output, "A plan needs both --podcast and --language.");
        }

        var targets = languages.Select(l => l.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (targets.FirstOrDefault(LanguageComparison.DefaultUnreviewed.Contains) is { } unreviewed)
        {
            return Refuse(output, $"'{unreviewed}' has no native-reviewed word list: it cannot be applied (#1966).");
        }

        if (File.Exists(request.Plan))
        {
            return Refuse(output, $"'{request.Plan}' already exists; it may hold your review. Give a new file name.");
        }

        var items = new List<LanguagePlanItem>();
        foreach (var name in names)
        {
            var fileKey = FileKeyFactory.GetFileKey(name);
            var matches = await podcastRepository
                .GetAllBy(x => x.Name == name || x.FileKey == name || x.FileKey == fileKey)
                .ToListAsync(cancellationToken);
            if (matches.Count != 1)
            {
                return Refuse(output, $"'{name}' matches {matches.Count} podcasts; name exactly one.");
            }

            if (matches[0].IsRemoved())
            {
                return Refuse(output, $"'{name}' is a removed podcast; no plan is made for one.");
            }

            items.AddRange(await PlanPodcast(matches[0], targets, output, cancellationToken));
        }

        var plan = new LanguagePlan(false, items.DistinctBy(i => i.EpisodeId).ToList());
        await File.WriteAllTextAsync(request.Plan, plan.ToJson(), cancellationToken);
        output.WriteLine($"Planned {plan.Items.Count} change(s) into '{request.Plan}'. Nothing was written to the catalogue.");
        output.WriteLine("Check each episode really is in that language, delete any item that is not, then run with --plan only.");
        return ExitOk;
    }

    private async Task<IEnumerable<LanguagePlanItem>> PlanPodcast(
        Podcast podcast, IReadOnlySet<string> targets, TextWriter output, CancellationToken cancellationToken)
    {
        var result = await classifier.Read(
            podcast, MaxEpisodesRead, LanguageComparison.DefaultUnreviewed, cancellationToken);
        if (result.Truncated)
        {
            output.WriteLine($"{podcast.Name}: only the first {MaxEpisodesRead} episodes were read.");
        }

        // Disagree only: weak and unreviewed rows are not authoritative.
        var items = result.Rows
            .Where(r => r.Verdict == LanguageVerdict.Disagree && targets.Contains(r.Detected!))
            .Select(r => new LanguagePlanItem(
                podcast.Id, podcast.Name, r.Id, r.Title,
                r.Description.Length <= DescriptionShown ? r.Description : r.Description[..DescriptionShown],
                r.Stored, r.Detected, $"{r.Evidence} | {r.Grade}"))
            .ToList();
        output.WriteLine($"{podcast.Name}: {items.Count} change(s) from {result.Rows.Count} episode(s).");
        foreach (var item in items)
        {
            output.WriteLine($"    {Label(item.OldLanguage)} -> {Label(item.NewLanguage)} | {item.Title} ({item.EpisodeId})");
        }

        return items;
    }

    private async Task<int> DryRun(
        LanguageApplyRequest request, LanguagePlan plan, TextWriter output, CancellationToken cancellationToken)
    {
        output.WriteLine($"DRY RUN of '{request.Plan}': nothing is written to the catalogue.");
        var changes = 0;
        foreach (var item in plan.Items)
        {
            var (state, _) = await Check(item);
            changes += state == ItemState.WouldChange ? 1 : 0;
            output.WriteLine(
                $"    [{Describe(state)}] {item.PodcastName} | {Label(item.OldLanguage)} -> {Label(item.NewLanguage)} | {item.Title} ({item.EpisodeId})");
        }

        output.WriteLine($"{changes} of {plan.Items.Count} would change.");
        output.WriteLine($"To apply exactly this list: --plan <file> --apply --approval \"{plan.ApprovalPhrase()}\" " +
                         (plan.Revert
                             ? "--backup-dir <the dump used for the apply being reverted>"
                             : "--backup-dir <today's CosmosDbDownloader folder>"));
        return ExitOk;
    }

    private async Task<int> Apply(
        LanguageApplyRequest request, LanguagePlan plan, TextWriter output, CancellationToken cancellationToken)
    {
        if (!string.Equals(request.Approval?.Trim(), plan.ApprovalPhrase(), StringComparison.Ordinal))
        {
            return Refuse(output, "The approval phrase does not match this plan. Dry-run it and use the phrase printed.");
        }

        if (!Uri.TryCreate(request.Api.TrimEnd('/') + "/", UriKind.Absolute, out var api) ||
            (api.Scheme != Uri.UriSchemeHttps && !api.IsLoopback))
        {
            return Refuse(output, "--api must be an https URL (or localhost): the token is sent to it.");
        }

        if (!curator.HasToken)
        {
            return Refuse(output, "No curator token: set the user secret 'curator:token' to a fresh one.");
        }

        // Only what this run would write: after a partial run a new dump already holds the new language for the rest.
        var toWrite = new List<LanguagePlanItem>();
        foreach (var item in plan.Items)
        {
            if ((await Check(item)).State == ItemState.WouldChange)
            {
                toWrite.Add(item);
            }
        }

        if (BackupProblem(request.BackupDirectory, plan, toWrite) is { } problem)
        {
            return Refuse(output, problem);
        }

        return await Write(
            request.Plan, plan, toWrite.Select(x => x.EpisodeId).ToHashSet(), api, output, cancellationToken);
    }

    /// <summary>
    /// Writes the plan's changes. The record of this run holds only what this run wrote, or may have written: an item
    /// goes in before its request, so an interrupted run keeps it, and comes out if the route refused it and the
    /// episode is unchanged. Skipped items never go in, so undoing the record leaves other people's edits alone.
    /// </summary>
    private async Task<int> Write(
        string planFile,
        LanguagePlan plan,
        IReadOnlySet<Guid> backedUp,
        Uri api,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var record = NewRecordPath(planFile, plan);
        var written = new List<LanguagePlanItem>();
        var count = 0;
        var skipped = 0;
        var notReindexed = new List<string>();
        output.WriteLine($"Record of this run (the plan that undoes it): '{record}'.");
        // Printed on every way out, a stopped or cancelled run included: a rerun skips these as already set, so this
        // list is the only record of what search still shows wrongly.
        try
        {
            foreach (var item in plan.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (state, current) = await Check(item);
                // An item that became writable after the backup check has no checked backup, so it waits for a rerun.
                if (state != ItemState.WouldChange || !backedUp.Contains(item.EpisodeId))
                {
                    skipped++;
                    var why = state == ItemState.WouldChange ? "changed during the run" : Describe(state);
                    output.WriteLine($"    skipped [{why}] {item.Title} ({item.EpisodeId})");
                    continue;
                }

                written.Add(item with { OldLanguage = current });
                SaveRecord(record, plan, written);

                LanguageWriteResult result;
                bool changed;
                try
                {
                    result = await curator.SetLanguage(
                        api, item.PodcastId, item.EpisodeId, item.NewLanguage, cancellationToken);
                    var after = await episodeRepository.GetEpisode(item.PodcastId, item.EpisodeId);
                    changed = after is not null && Same(after.Language, item.NewLanguage);
                    if (!result.Accepted)
                    {
                        if (after is not null && !changed)
                        {
                            written.RemoveAt(written.Count - 1);
                            SaveRecord(record, plan, written);
                        }

                        return Stop(output, item, $"the PATCH was not accepted (the route answered {result.Status})",
                            count, record);
                    }
                }
                // Whatever failed, after the request went out the write is unconfirmed; say so, cancellation included.
                catch (Exception e)
                {
                    return Stop(output, item,
                        $"the request or its read-back failed, was cancelled or timed out, so this write is unconfirmed (it is in the record): {e.Message}",
                        count, record);
                }

                if (!changed)
                {
                    return Stop(output, item,
                        "the read-back does not show the new language (the write is in the record)", count, record);
                }

                count++;
                output.WriteLine($"    written {Label(current)} -> {Label(item.NewLanguage)} | {item.Title} ({item.EpisodeId})");
                if (!result.Reindexed)
                {
                    notReindexed.Add(
                        $"{item.EpisodeId} (indexer: {result.SearchIndexerState ?? "not reported"}) {item.Title}");
                }
            }

            output.WriteLine($"Done: {count} written and read back, {skipped} skipped.");
            return notReindexed.Count == 0 ? ExitOk : ExitFailed;
        }
        finally
        {
            ReportNotReindexed(output, notReindexed);
        }
    }

    private static void ReportNotReindexed(TextWriter output, IReadOnlyCollection<string> notReindexed)
    {
        if (notReindexed.Count == 0)
        {
            return;
        }

        output.WriteLine($"NOT RE-INDEXED: {notReindexed.Count} written but not re-indexed in search:");
        foreach (var line in notReindexed)
        {
            output.WriteLine($"    {line}");
        }
    }

    private enum ItemState
    {
        WouldChange,
        AlreadySet,
        ChangedSincePlan,
        NotFound
    }

    private async Task<(ItemState State, string? Current)> Check(LanguagePlanItem item)
    {
        var episode = await episodeRepository.GetEpisode(item.PodcastId, item.EpisodeId);
        if (episode is null || episode.Removed)
        {
            return (ItemState.NotFound, null);
        }

        if (Same(episode.Language, item.NewLanguage))
        {
            return (ItemState.AlreadySet, episode.Language);
        }

        return Same(episode.Language, item.OldLanguage)
            ? (ItemState.WouldChange, episode.Language)
            : (ItemState.ChangedSincePlan, episode.Language);
    }

    private static string? Invalid(LanguagePlan plan, int maxPerPodcast)
    {
        if (plan.Items.Count == 0)
        {
            return "The plan is empty.";
        }

        if (plan.Items.GroupBy(i => i.EpisodeId).Any(g => g.Count() > 1))
        {
            return "The plan lists an episode twice.";
        }

        // A revert restores whatever was there, which the backup proves; only an apply chooses a language.
        if (!plan.Revert)
        {
            if (plan.Items.FirstOrDefault(i => i.NewLanguage is not null &&
                                               LanguageComparison.DefaultUnreviewed.Contains(i.NewLanguage)) is
                { } unreviewed)
            {
                return $"'{unreviewed.NewLanguage}' has no native-reviewed word list: it cannot be applied (#1966).";
            }

            if (plan.Items.FirstOrDefault(i => i.NewLanguage is null ||
                                               !CatalogueLanguageDetector.DetectableCodes.Contains(i.NewLanguage)) is
                { } unknown)
            {
                return $"'{Label(unknown.NewLanguage)}' is not a language code this tool sets " +
                       $"(episode {unknown.EpisodeId}).";
            }
        }

        var over = plan.Items.GroupBy(i => i.PodcastId).FirstOrDefault(g => g.Count() > maxPerPodcast);
        return over is null
            ? null
            : $"'{over.First().PodcastName}' has {over.Count()} changes, over the cap of {maxPerPodcast} (--max-per-podcast).";
    }

    /// <summary>
    /// Every planned episode must be in the dump with the language from before the apply: the one an apply replaces,
    /// or the one a revert restores. An apply also needs the dump to be recent; a revert uses the apply's dump.
    /// </summary>
    private string? BackupProblem(string? directory, LanguagePlan plan, IReadOnlyList<LanguagePlanItem> toWrite)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return plan.Revert
                ? "A revert needs --backup-dir: the dump used for the apply it reverts."
                : "--apply needs --backup-dir: a CosmosDbDownloader folder made in the last 12 hours.";
        }

        var oldest = timeProvider.GetUtcNow().UtcDateTime - BackupAge;
        foreach (var item in toWrite)
        {
            var file = Path.Combine(directory, "episode", $"{item.EpisodeId}.json");
            if (!File.Exists(file))
            {
                return $"The backup has no file for episode {item.EpisodeId}.";
            }

            if (!plan.Revert && File.GetLastWriteTimeUtc(file) < oldest)
            {
                return $"The backup file for episode {item.EpisodeId} is over 12 hours old. Take a new dump.";
            }

            string? backedUp;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                backedUp = document.RootElement.TryGetProperty("lang", out var lang) ? lang.GetString() : null;
            }
            catch (JsonException)
            {
                return $"The backup file for episode {item.EpisodeId} is not readable JSON.";
            }

            var expected = plan.Revert ? item.NewLanguage : item.OldLanguage;
            if (!Same(backedUp, expected))
            {
                return $"The backup holds '{Label(backedUp)}' for episode {item.EpisodeId}, not '{Label(expected)}'.";
            }
        }

        return null;
    }

    /// <summary>One record per run, so a rerun or an edited plan never overwrites what an earlier run wrote.</summary>
    private string NewRecordPath(string planFile, LanguagePlan plan)
    {
        var kind = plan.Revert ? "redo" : "revert";
        var stamp = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMddTHHmmssfff'Z'", CultureInfo.InvariantCulture);
        var path = Path.ChangeExtension(planFile, $".{kind}-{stamp}.json");
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.ChangeExtension(planFile, $".{kind}-{stamp}-{n}.json");
        }

        return path;
    }

    private static void SaveRecord(string path, LanguagePlan plan, List<LanguagePlanItem> written)
    {
        if (written.Count == 0)
        {
            File.Delete(path);
            return;
        }

        var temporary = path + ".tmp";
        File.WriteAllText(temporary, new LanguagePlan(plan.Revert, written).Reversed().ToJson());
        File.Move(temporary, path, true);
    }

    private int Stop(TextWriter output, LanguagePlanItem item, string reason, int written, string record)
    {
        logger.LogError("Language apply stopped at episode {EpisodeId}: {Reason}.", item.EpisodeId, reason);
        output.WriteLine(
            $"STOPPED at {item.Title} ({item.EpisodeId}): {reason}. {written} written before it. " +
            (File.Exists(record) ? $"Record: '{record}'." : "Nothing to undo from this run."));
        return ExitFailed;
    }

    private static int Refuse(TextWriter output, string reason)
    {
        output.WriteLine($"Refused: {reason}");
        return ExitRefused;
    }

    /// <summary>
    /// The stored strings, with null, empty and any English tag as one value. A region a curator added (sw to sw-KE)
    /// is an edit; only the report grades by language alone.
    /// </summary>
    private static bool Same(string? left, string? right) =>
        string.Equals(Comparable(left), Comparable(right), StringComparison.OrdinalIgnoreCase);

    private static string Comparable(string? language) =>
        LanguageComparison.StoredCode(language) == "en" ? "en" : language!.Trim();

    private static string Label(string? language) => LanguageComparison.StoredLabel(language);

    private static string Describe(ItemState state) => state switch
    {
        ItemState.WouldChange => "would change",
        ItemState.AlreadySet => "already set",
        ItemState.ChangedSincePlan => "changed since the plan",
        _ => "not found or removed"
    };

    private static string[] Trimmed(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().ToArray();
}
