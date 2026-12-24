using System.Text.Json;
using EpisodeLanguageRedetectReport;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace EpisodeLanguageRedetectApply;

/// <summary>
/// #1966 (slice B of #1957): sets <c>Episode.Language</c> on reviewed episodes only. Three steps: make a plan from
/// the report's authoritative disagreements; dry-run the (possibly edited) plan, which writes the revert file and
/// prints its approval phrase; apply it with that phrase and a fresh backup. It never changes a podcast, its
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
        if (!plan.Revert)
        {
            var revertFile = await WriteRevert(request.Plan, plan, cancellationToken);
            output.WriteLine($"Revert file: '{revertFile}'.");
        }

        output.WriteLine($"To apply exactly this list: --plan <file> --apply --approval \"{plan.ApprovalPhrase()}\"" +
                         (plan.Revert ? string.Empty : " --backup-dir <today's CosmosDbDownloader folder>"));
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

        // A revert restores what the apply's backup and revert file recorded, so it needs no second backup.
        if (!plan.Revert && BackupProblem(request.BackupDirectory, plan) is { } problem)
        {
            return Refuse(output, problem);
        }

        if (!plan.Revert)
        {
            output.WriteLine($"Revert file: '{await WriteRevert(request.Plan, plan, cancellationToken)}'.");
        }

        var written = 0;
        var skipped = 0;
        foreach (var item in plan.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (state, _) = await Check(item);
            if (state != ItemState.WouldChange)
            {
                skipped++;
                output.WriteLine($"    skipped [{Describe(state)}] {item.Title} ({item.EpisodeId})");
                continue;
            }

            bool accepted;
            try
            {
                accepted = await curator.SetLanguage(
                    api, item.PodcastId, item.EpisodeId, item.NewLanguage, cancellationToken);
            }
            catch (HttpRequestException e)
            {
                return Stop(output, item, $"the request failed ({e.Message})", written);
            }

            if (!accepted)
            {
                return Stop(output, item, "the PATCH was not accepted", written);
            }

            var after = await episodeRepository.GetEpisode(item.PodcastId, item.EpisodeId);
            if (after is null || !Same(after.Language, item.NewLanguage))
            {
                return Stop(output, item, "the read-back does not show the new language", written);
            }

            written++;
            output.WriteLine($"    written {Label(item.OldLanguage)} -> {Label(item.NewLanguage)} | {item.Title} ({item.EpisodeId})");
        }

        output.WriteLine($"Done: {written} written and read back, {skipped} skipped.");
        return ExitOk;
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

        if (!plan.Revert &&
            plan.Items.FirstOrDefault(i => i.NewLanguage is not null &&
                                           LanguageComparison.DefaultUnreviewed.Contains(
                                               LanguageComparison.StoredCode(i.NewLanguage))) is { } unreviewed)
        {
            return $"'{unreviewed.NewLanguage}' has no native-reviewed word list: it cannot be applied (#1966).";
        }

        var over = plan.Items.GroupBy(i => i.PodcastId).FirstOrDefault(g => g.Count() > maxPerPodcast);
        return over is null
            ? null
            : $"'{over.First().PodcastName}' has {over.Count()} changes, over the cap of {maxPerPodcast} (--max-per-podcast).";
    }

    /// <summary>Every planned episode must be in the dump, written recently, with the language the plan replaces.</summary>
    private string? BackupProblem(string? directory, LanguagePlan plan)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return "--apply needs --backup-dir: a CosmosDbDownloader folder made in the last 12 hours.";
        }

        var oldest = timeProvider.GetUtcNow().UtcDateTime - BackupAge;
        foreach (var item in plan.Items)
        {
            var file = Path.Combine(directory, "episode", $"{item.EpisodeId}.json");
            if (!File.Exists(file))
            {
                return $"The backup has no file for episode {item.EpisodeId}.";
            }

            if (File.GetLastWriteTimeUtc(file) < oldest)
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

            if (!Same(backedUp, item.OldLanguage))
            {
                return $"The backup holds '{Label(backedUp)}' for episode {item.EpisodeId}, not '{Label(item.OldLanguage)}'.";
            }
        }

        return null;
    }

    /// <summary>
    /// Written before anything changes. The name carries the plan's hash, so a later edit of the plan cannot
    /// overwrite the revert file of an earlier apply. Items never applied show as already set when it is run.
    /// </summary>
    private static async Task<string> WriteRevert(
        string planFile, LanguagePlan plan, CancellationToken cancellationToken)
    {
        var path = Path.ChangeExtension(planFile, $".revert-{plan.ApprovalPhrase().Split(' ')[^1]}.json");
        await File.WriteAllTextAsync(path, plan.Reversed().ToJson(), cancellationToken);
        return path;
    }

    private int Stop(TextWriter output, LanguagePlanItem item, string reason, int written)
    {
        logger.LogError("Language apply stopped at episode {EpisodeId}: {Reason}.", item.EpisodeId, reason);
        output.WriteLine($"STOPPED at {item.Title} ({item.EpisodeId}): {reason}. {written} written before it.");
        return ExitFailed;
    }

    private static int Refuse(TextWriter output, string reason)
    {
        output.WriteLine($"Refused: {reason}");
        return ExitRefused;
    }

    private static bool Same(string? left, string? right) =>
        LanguageComparison.StoredCode(left) == LanguageComparison.StoredCode(right);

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
