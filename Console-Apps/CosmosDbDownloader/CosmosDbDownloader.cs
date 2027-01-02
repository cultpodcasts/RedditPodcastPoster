using System.Text.Json;
using System.Threading.Channels;
using Spectre.Console;
using static RedditPodcastPoster.Models.Cosmos.FileKeyFactory;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.TitleCasing;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Writers;
using RedditPodcastPoster.Text.KnownTerms;

namespace CosmosDbDownloader;

public class CosmosDbDownloader(
    ISafeFileEntityWriter fileWriter,
    IFileRepository fileRepository,
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ISubjectRepository subjectRepository,
    ILookupRepository lookupRepository,
    ILanguageTitleCasingRulesRepository titleCasingRulesRepository,
    IDiscoveryResultsRepository discoveryResultsRepository,
    IPushSubscriptionRepository pushSubscriptionRepository,
    IPersonRepository personRepository,
    IFilmRepository filmRepository,
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsPodcastRepository newsPodcastRepository,
    INewsReportRepository newsReportRepository,
    IStagedSubmissionRepository stagedSubmissionRepository,
    IDiscoverySubmissionsRepository discoverySubmissionsRepository,
    IFileKeyClaimBackupReader fileKeyClaimReader,
    IParentMergeBackupStore parentMergeBackupStore,
    ILateUploadHoldStore lateUploadHoldStore,
    IJsonSerializerOptionsProvider jsonSerializerOptionsProvider)
{
    private const string FileExtension = ".json";

    /// <summary>
    /// Bounded concurrency for serialize + disk write. Cosmos feed iteration stays single-threaded
    /// per container (FeedIterator is not safe for concurrent MoveNext).
    /// </summary>
    private static readonly int WriteParallelism = Math.Clamp(Environment.ProcessorCount * 2, 4, 16);

    private static readonly char[] WindowsInvalidFileNameChars =
        Path.GetInvalidFileNameChars()
            .Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*'])
            .Concat(Enumerable.Range(0, 32).Select(i => (char)i))
            .Distinct()
            .ToArray();

    private readonly JsonSerializerOptions _jsonOptions = jsonSerializerOptionsProvider.GetJsonSerializerOptions();
    private bool _overwrite;

    public async Task Run(CosmosDbDownloaderRequest request)
    {
        var selection = DownloadContainerSelection.FromRequest(request);
        _overwrite = request.Overwrite;
        AnsiConsole.MarkupLine(
            $"[grey]Write parallelism:[/] {WriteParallelism} (Cosmos reads stay sequential per container)");
        AnsiConsole.MarkupLine(
            $"[grey]Containers:[/] {string.Join(", ", selection.EnabledNames)}");
        AnsiConsole.MarkupLine(
            $"[grey]Overwrite:[/] {(_overwrite ? "yes" : "no (existing files are errors)")}");

        await AnsiConsole.Progress()
            .AutoClear(false)
            .HideCompleted(false)
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new RemainingTimeColumn(),
                new SpinnerColumn())
            .StartAsync(async ctx =>
            {
                await TestFileKeysPerContainer(ctx, selection);

                var downloads = new List<Task>();
                if (selection.Podcasts)
                {
                    downloads.Add(DownloadPodcasts(ctx.AddTask("Podcasts")));
                }

                if (selection.Episodes)
                {
                    downloads.Add(DownloadEpisodes(ctx.AddTask("Episodes")));
                }

                if (selection.LookUps)
                {
                    downloads.Add(DownloadLookUps(ctx.AddTask("LookUps")));
                }

                if (selection.TitleCasing)
                {
                    downloads.Add(DownloadTitleCasingRules(ctx.AddTask("Title-casing rules")));
                }

                if (selection.Subjects)
                {
                    downloads.Add(DownloadSubjects(ctx.AddTask("Subjects")));
                }

                if (selection.Discovery)
                {
                    downloads.Add(DownloadDiscoveryResultsDocuments(ctx.AddTask("Discovery results")));
                }

                if (selection.PushSubscriptions)
                {
                    downloads.Add(DownloadPushSubscriptions(ctx.AddTask("Push subscriptions")));
                }

                if (selection.People)
                {
                    downloads.Add(DownloadPeople(ctx.AddTask("People")));
                }

                if (selection.Films)
                {
                    downloads.Add(DownloadFilms(ctx.AddTask("Films")));
                }

                if (selection.TvShows)
                {
                    downloads.Add(DownloadTvShows(ctx.AddTask("TvShows")));
                }

                if (selection.TvShowEpisodes)
                {
                    downloads.Add(DownloadTvShowEpisodes(ctx.AddTask("TvShowEpisodes")));
                }

                if (selection.NewsOrganisations)
                {
                    downloads.Add(DownloadNewsOrganisations(ctx.AddTask("NewsOrganisations")));
                }

                if (selection.NewsShows)
                {
                    downloads.Add(DownloadNewsShows(ctx.AddTask("NewsShows")));
                }

                if (selection.NewsPodcasts)
                {
                    downloads.Add(DownloadNewsPodcasts(ctx.AddTask("NewsPodcasts")));
                }

                if (selection.NewsReports)
                {
                    downloads.Add(DownloadNewsReports(ctx.AddTask("NewsReports")));
                }

                if (selection.StagedSubmissions)
                {
                    downloads.Add(DownloadStagedSubmissions(ctx.AddTask("StagedSubmissions")));
                }

                if (selection.DiscoverySubmissions)
                {
                    downloads.Add(DownloadDiscoverySubmissions(ctx.AddTask("DiscoverySubmissions")));
                }

                if (selection.FileKeyClaims)
                {
                    downloads.Add(DownloadFileKeyClaims(ctx.AddTask("FileKeyClaims")));
                }

                if (selection.ParentMergeBackups)
                {
                    downloads.Add(DownloadParentMergeBackups(ctx.AddTask("ParentMergeBackups")));
                }

                if (selection.LateUploadHolds)
                {
                    downloads.Add(DownloadLateUploadHolds(ctx.AddTask("LateUploadHolds")));
                }

                await Task.WhenAll(downloads);
            });

        AnsiConsole.MarkupLine("[green]Finished downloading selected containers.[/]");
    }

    private async Task TestFileKeysPerContainer(ProgressContext ctx, DownloadContainerSelection selection)
    {
        var checks = new List<Task>();

        if (selection.Podcasts)
        {
            checks.Add(ValidateFileKeys(
                podcastRepository.GetAll().Select(p => p.FileKey),
                "Podcasts",
                ctx.AddTask("File-key check: Podcasts", maxValue: 1)));
        }

        if (selection.Subjects)
        {
            checks.Add(ValidateFileKeys(
                subjectRepository.GetAll().Select(s => s.FileKey),
                "Subjects",
                ctx.AddTask("File-key check: Subjects", maxValue: 1)));
        }

        if (selection.Discovery)
        {
            checks.Add(ValidateFileKeys(
                discoveryResultsRepository.GetAll().Select(d => d.FileKey),
                "Discovery Results",
                ctx.AddTask("File-key check: Discovery", maxValue: 1)));
        }

        if (selection.PushSubscriptions)
        {
            checks.Add(ValidateFileKeys(
                pushSubscriptionRepository.GetAll().Select(p => p.FileKey),
                "Push Subscriptions",
                ctx.AddTask("File-key check: Push subscriptions", maxValue: 1)));
        }

        if (selection.TitleCasing)
        {
            checks.Add(ValidateFileKeys(
                titleCasingRulesRepository.GetAll().Select(t => t.FileKey),
                "TitleCasingRules",
                ctx.AddTask("File-key check: Title-casing", maxValue: 1)));
        }

        if (selection.LookUps)
        {
            checks.Add(ValidateLookUpFileKeys(ctx.AddTask("File-key check: LookUps", maxValue: 1)));
        }

        if (selection.Films)
        {
            checks.Add(ValidateFileKeys(
                filmRepository.GetAll().Select(f => f.FileKey),
                "Films",
                ctx.AddTask("File-key check: Films", maxValue: 1)));
        }

        if (selection.TvShows)
        {
            checks.Add(ValidateFileKeys(
                tvShowRepository.GetAll().Select(t => t.FileKey),
                "TvShows",
                ctx.AddTask("File-key check: TvShows", maxValue: 1)));
        }

        if (selection.NewsOrganisations)
        {
            checks.Add(ValidateFileKeys(
                newsOrganisationRepository.GetAll().Select(n => n.FileKey),
                "NewsOrganisations",
                ctx.AddTask("File-key check: NewsOrganisations", maxValue: 1)));
        }

        if (selection.NewsShows)
        {
            checks.Add(ValidateFileKeys(
                newsShowRepository.GetAll().Select(n => n.FileKey),
                "NewsShows",
                ctx.AddTask("File-key check: NewsShows", maxValue: 1)));
        }

        if (selection.NewsPodcasts &&
            await OptionalContainer.CountOrNullWhenMissing(newsPodcastRepository.Count) is not null)
        {
            checks.Add(ValidateFileKeys(
                newsPodcastRepository.GetAll().Select(n => n.FileKey),
                "NewsPodcasts",
                ctx.AddTask("File-key check: NewsPodcasts", maxValue: 1)));
        }

        if (checks.Count > 0)
        {
            await Task.WhenAll(checks);
        }
    }

    private async Task ValidateLookUpFileKeys(ProgressTask progress)
    {
        var keys = new List<string>();
        foreach (var item in await LoadLookUpDocuments())
        {
            keys.Add(item.FileKey);
        }

        ValidateFileKeyList(keys, "LookUps");
        progress.Increment(1);
        progress.StopTask();
    }

    private static async Task ValidateFileKeys(
        IAsyncEnumerable<string> allFileKeys,
        string containerName,
        ProgressTask progress)
    {
        var keys = new List<string>();
        await foreach (var fileKey in allFileKeys)
        {
            keys.Add(fileKey);
        }

        ValidateFileKeyList(keys, containerName);
        progress.Increment(1);
        progress.StopTask();
    }

    private static void ValidateFileKeyList(IReadOnlyList<string> fileKeys, string containerName)
    {
        var invalid = new List<string>();
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var fileKey in fileKeys)
        {
            if (!distinct.Add(fileKey ?? string.Empty))
            {
                duplicate.Add(fileKey ?? string.Empty);
            }

            if (!IsValidWindowsFileName(fileKey))
            {
                invalid.Add(fileKey ?? "(null/empty)");
            }
        }

        if (duplicate.Count > 0 || invalid.Count > 0)
        {
            var parts = new List<string>();
            if (duplicate.Count > 0)
            {
                parts.Add($"duplicate file-keys: '{string.Join("', '", duplicate)}'");
            }

            if (invalid.Count > 0)
            {
                parts.Add(
                    $"invalid Windows file-keys (must not contain {FormatInvalidFileNameChars()}): '{string.Join("', '", invalid)}'");
            }

            throw new InvalidOperationException(
                $"File-key validation failed for {containerName} — {string.Join("; ", parts)}. Fix Cosmos data before downloading.");
        }
    }

    private static bool IsValidWindowsFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName is "." or "..")
        {
            return false;
        }

        return fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static string FormatInvalidFileNameChars()
    {
        var chars = Path.GetInvalidFileNameChars()
            .Where(c => !char.IsControl(c))
            .Select(c => c.ToString())
            .ToArray();
        return string.Join(' ', chars);
    }

    private async Task DownloadPodcasts(ProgressTask progress)
    {
        var count = await podcastRepository.Count();
        progress.MaxValue = Math.Max(count, 1);
        Directory.CreateDirectory("podcast");

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await WriteAllParallelAsync(
            podcastRepository.GetAll(),
            podcast => WriteJson("podcast", podcast.FileKey, podcast),
            progress);
        progress.StopTask();
    }

    private async Task DownloadEpisodes(ProgressTask progress)
    {
        var count = await episodeRepository.Count();
        progress.MaxValue = Math.Max(count, 1);
        Directory.CreateDirectory("episode");

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await WriteAllParallelAsync(
            episodeRepository.GetAll(),
            episode => WriteJson("episode", episode.Id.ToString(), episode),
            progress);
        progress.StopTask();
    }

    private async Task DownloadPeople(ProgressTask progress)
    {
        var count = await personRepository.Count();
        progress.MaxValue = Math.Max(count, 1);
        Directory.CreateDirectory("person");

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        // People are named by id (they have no file key), same as episodes. Never Save() people.
        await WriteAllParallelAsync(
            personRepository.GetAll(),
            person => WriteJson("person", person.Id.ToString(), person),
            progress);
        progress.StopTask();
    }

    private Task DownloadFilms(ProgressTask progress) =>
        DownloadFileKeyed(progress, filmRepository, "film", film => film.FileKey);

    private Task DownloadTvShows(ProgressTask progress) =>
        DownloadFileKeyed(progress, tvShowRepository, "tvshow", show => show.FileKey);

    private Task DownloadNewsOrganisations(ProgressTask progress) =>
        DownloadFileKeyed(progress, newsOrganisationRepository, "newsorganisation", org => org.FileKey);

    private Task DownloadNewsShows(ProgressTask progress) =>
        DownloadFileKeyed(progress, newsShowRepository, "newsshow", show => show.FileKey);

    /// <summary>
    /// News podcasts (ADR 0008), named by file key. The container is created by IaC after this code can ship, so a
    /// missing container is skipped with a warning.
    /// </summary>
    private async Task DownloadNewsPodcasts(ProgressTask progress)
    {
        if (await OptionalContainer.CountOrNullWhenMissing(newsPodcastRepository.Count) is null)
        {
            AnsiConsole.MarkupLine(
                "[yellow]NewsPodcasts container not found; skipped (it is created by the infrastructure deploy).[/]");
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await DownloadFileKeyed(progress, newsPodcastRepository, "newspodcast", podcast => podcast.FileKey);
    }

    private Task DownloadTvShowEpisodes(ProgressTask progress) =>
        DownloadFileKeyed(progress, tvShowEpisodeRepository, "tvshowepisode", episode => episode.Id.ToString());

    private Task DownloadNewsReports(ProgressTask progress) =>
        DownloadFileKeyed(progress, newsReportRepository, "newsreport", report => report.Id.ToString());

    /// <summary>
    /// Staged submits (#1211; Jon: included in backups). Named by id like episodes. The container is created by
    /// IaC after this code can ship, so a missing container is skipped with a warning rather than failing the backup.
    /// </summary>
    private async Task DownloadStagedSubmissions(ProgressTask progress)
    {
        if (await OptionalContainer.CountOrNullWhenMissing(stagedSubmissionRepository.Count) is null)
        {
            AnsiConsole.MarkupLine(
                "[yellow]StagedSubmissions container not found; skipped (it is created by the infrastructure deploy).[/]");
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await DownloadFileKeyed(progress, stagedSubmissionRepository, "stagedsubmission", item => item.Id.ToString());
    }

    /// <summary>
    /// Rows saved before a parent merge (#1921), one file per merge and item. The container is created by IaC after
    /// this code can ship, so a missing container is skipped with a warning.
    /// </summary>
    private async Task DownloadParentMergeBackups(ProgressTask progress)
    {
        if (await OptionalContainer.CountOrNullWhenMissing(parentMergeBackupStore.Count) is null)
        {
            AnsiConsole.MarkupLine(
                "[yellow]ParentMergeBackups container not found; skipped (it is created by the infrastructure deploy).[/]");
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await DownloadFileKeyed(
            progress,
            () => parentMergeBackupStore.Count(),
            parentMergeBackupStore.GetAll(),
            "parentmergebackup",
            row => $"{row.MergeId}_{row.Id}");
    }

    /// <summary>
    /// Held late uploads (#2308): an undecided upload may not be found again by indexing, so it is backed up. A missing
    /// container is skipped, as it is created by IaC after this code can ship.
    /// </summary>
    private async Task DownloadLateUploadHolds(ProgressTask progress)
    {
        if (await OptionalContainer.CountOrNullWhenMissing(lateUploadHoldStore.Count) is null)
        {
            AnsiConsole.MarkupLine(
                "[yellow]LateUploadHolds container not found; skipped (it is created by the infrastructure deploy).[/]");
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await DownloadFileKeyed(
            progress,
            () => lateUploadHoldStore.Count(),
            lateUploadHoldStore.GetAll(),
            "lateuploadhold",
            hold => hold.Id.ToString());
    }

    /// <summary>
    /// Discovery-curation submissions (#1765): durable audit records (no ttl; submitter/supervisor sets, history),
    /// named by id like staged submissions.
    /// </summary>
    private Task DownloadDiscoverySubmissions(ProgressTask progress) =>
        DownloadFileKeyed(
            progress,
            () => discoverySubmissionsRepository.Count(),
            discoverySubmissionsRepository.GetAll(),
            "discoverysubmission",
            item => item.Id.ToString());

    /// <summary>
    /// Every FileKeyClaims row (#1765, ADR 0005): committed permanent claims plus any live uncommitted leases.
    /// Partition key is <c>/id</c> (Infrastructure/cosmos-db.bicep). Claim ids look like <c>filekey:{key}</c>, so the
    /// colon is replaced by <c>_</c> explicitly in the file name (not left to the OS-dependent invalid-char set); the
    /// content keeps the real id. Two claims cannot share a file name: every id has the single <c>filekey:</c> prefix
    /// and a lowercased key that already passes the file-name check, so the only replaced char is that one colon.
    /// Should that ever change, a collision fails without <c>--overwrite</c> but would silently overwrite with it.
    /// </summary>
    private Task DownloadFileKeyClaims(ProgressTask progress) =>
        DownloadFileKeyed(
            progress,
            () => fileKeyClaimReader.Count(),
            fileKeyClaimReader.GetAll(),
            "filekeyclaim",
            claim => claim.Id.Replace(':', '_'));

    private Task DownloadFileKeyed<T>(
        ProgressTask progress,
        IRepository<T> repository,
        string folder,
        Func<T, string> fileKey)
        where T : notnull =>
        DownloadFileKeyed(progress, repository.Count, repository.GetAll(), folder, fileKey);

    private async Task DownloadFileKeyed<T>(
        ProgressTask progress,
        Func<Task<int>> countItems,
        IAsyncEnumerable<T> items,
        string folder,
        Func<T, string> fileKey)
        where T : notnull
    {
        var count = await countItems();
        progress.MaxValue = Math.Max(count, 1);
        Directory.CreateDirectory(folder);

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await WriteAllParallelAsync(
            items,
            item => WriteJson(folder, fileKey(item), item),
            progress);
        progress.StopTask();
    }

    private async Task DownloadSubjects(ProgressTask progress)
    {
        var count = await subjectRepository.Count();
        progress.MaxValue = Math.Max(count, 1);

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        // File-key backfill may Save() to Cosmos — keep enumeration + save sequential.
        await foreach (var subject in subjectRepository.GetAll())
        {
            if (string.IsNullOrWhiteSpace(subject.FileKey))
            {
                subject.FileKey = GetFileKey(subject.Name);
                await subjectRepository.Save(subject);
            }

            await WriteEntityAsync(subject);
            progress.Increment(1);
        }

        progress.StopTask();
    }

    private async Task DownloadDiscoveryResultsDocuments(ProgressTask progress)
    {
        var count = await discoveryResultsRepository.Count();
        progress.MaxValue = Math.Max(count, 1);

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await foreach (var document in discoveryResultsRepository.GetAll())
        {
            if (string.IsNullOrWhiteSpace(document.FileKey))
            {
                document.FileKey = GetFileKey("dr " + document.Id);
                await discoveryResultsRepository.Save(document);
            }

            await WriteEntityAsync(document);
            progress.Increment(1);
        }

        progress.StopTask();
    }

    private async Task DownloadPushSubscriptions(ProgressTask progress)
    {
        var count = await pushSubscriptionRepository.Count();
        progress.MaxValue = Math.Max(count, 1);

        if (count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await foreach (var subscription in pushSubscriptionRepository.GetAll())
        {
            if (string.IsNullOrWhiteSpace(subscription.FileKey))
            {
                subscription.FileKey = GetFileKey("ps_" + subscription.Id);
                await pushSubscriptionRepository.Save(subscription);
            }

            await WriteEntityAsync(subscription);
            progress.Increment(1);
        }

        progress.StopTask();
    }

    /// <summary>
    /// Downloads known LookUps document types via typed repository getters into <c>lookups/</c>.
    /// Title-casing known terms live in the TitleCasingRules container (<c>titlecasing/</c>).
    /// </summary>
    private async Task DownloadLookUps(ProgressTask progress)
    {
        Directory.CreateDirectory("lookups");
        var items = await LoadLookUpDocuments();

        progress.MaxValue = Math.Max(items.Count, 1);
        if (items.Count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        await Parallel.ForEachAsync(
            items,
            new ParallelOptions { MaxDegreeOfParallelism = WriteParallelism },
            async (item, _) =>
            {
                // Serialize the runtime type — CosmoSelector would drop derived members.
                await WriteJson(item.GetType(), "lookups", item.FileKey, item);
                progress.Increment(1);
            });

        progress.StopTask();
    }

    private async Task<List<IFileKeyed>> LoadLookUpDocuments()
    {
        IFileKeyed?[] candidates =
        [
            await lookupRepository.GetEliminationTerms(),
            await lookupRepository.GetDiscoveryScheduleConfig(),
            await lookupRepository.GetSupportedLanguagesConfig(),
            await lookupRepository.GetKnownTerms<KnownTerms>(),
            await lookupRepository.GetHomePageCache(),
            await lookupRepository.GetYouTubeQuotaReport(),
            await lookupRepository.GetYouTubeIndexerKeyState(),
            await lookupRepository.GetYouTubeQuotaUsageState(),
            await lookupRepository.GetYouTubeThumbnailRecheckCursor(),
        ];

        return candidates.OfType<IFileKeyed>().ToList();
    }

    private async Task DownloadTitleCasingRules(ProgressTask progress)
    {
        Directory.CreateDirectory("titlecasing");
        var documents = new List<TitleCasingRulesDocument>();
        await foreach (var document in titleCasingRulesRepository.GetAll())
        {
            documents.Add(document);
        }

        progress.MaxValue = Math.Max(documents.Count, 1);

        if (documents.Count == 0)
        {
            progress.Increment(1);
            progress.StopTask();
            return;
        }

        // Small container — write sequentially so a bad FileKey (e.g. Universal "*") fails loudly
        // instead of looking like a hung parallel progress bar at N-1/N.
        foreach (var document in documents)
        {
            await WriteJson("titlecasing", document.FileKey, document);
            progress.Increment(1);
        }

        progress.StopTask();
    }

    /// <summary>
    /// Single Cosmose reader + N disk writers via a bounded channel. Avoids concurrent
    /// FeedIterator.MoveNext (unsafe) while overlapping serialize/write with the next page fetch.
    /// </summary>
    private static async Task WriteAllParallelAsync<T>(
        IAsyncEnumerable<T> source,
        Func<T, Task> writeAsync,
        ProgressTask progress)
    {
        var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(WriteParallelism * 2)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = true
        });

        var writers = Enumerable.Range(0, WriteParallelism).Select(async _ =>
        {
            await foreach (var item in channel.Reader.ReadAllAsync())
            {
                await writeAsync(item);
                progress.Increment(1);
            }
        }).ToArray();

        try
        {
            await foreach (var item in source)
            {
                await channel.Writer.WriteAsync(item);
            }

            channel.Writer.Complete();
            await Task.WhenAll(writers);
        }
        catch (Exception)
        {
            channel.Writer.TryComplete();
            try
            {
                await Task.WhenAll(writers);
            }
            catch
            {
                // Prefer the producer/write failure that started the shutdown.
            }

            throw;
        }
    }

    /// <summary>
    /// Windows rejects <c>*</c> and other invalid filename chars. Universal title-casing
    /// rules use language <c>*</c>, so FileKey <c>TitleCasingRules-*</c> must be sanitised
    /// or the write hangs the progress bar at (n-1)/n after en/es succeed.
    /// </summary>
    private static string ToSafeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new InvalidOperationException("Cannot write a file with an empty name.");
        }

        var safe = fileName.Replace(
            TitleCasingRulesDocument.UniversalLanguageKey,
            "universal",
            StringComparison.Ordinal);

        // Windows-invalid characters are replaced on every OS (Linux's invalid set is only '/' and NUL),
        // so a backup taken on one OS restores on another and file names do not depend on the host.
        foreach (var c in WindowsInvalidFileNameChars)
        {
            safe = safe.Replace(c, '_');
        }

        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..")
        {
            throw new InvalidOperationException(
                $"File name '{fileName}' sanitised to an invalid Windows name '{safe}'.");
        }

        return safe;
    }

    private async Task WriteEntityAsync<T>(T data) where T : RedditPodcastPoster.Models.Cosmos.CosmosSelector, IFileKeyed
    {
        var path = fileRepository.GetFilePath(data);
        EnsureWritable(path, data.FileKey);
        if (_overwrite)
        {
            await fileRepository.Write(data);
            return;
        }

        await fileWriter.Write(data);
    }

    private void EnsureWritable(string path, string displayName)
    {
        if (!File.Exists(path))
        {
            return;
        }

        if (!_overwrite)
        {
            throw new InvalidOperationException(
                $"File '{path}' already exists when writing item '{displayName}'. Re-run with --overwrite to replace it.");
        }

        File.Delete(path);
    }

    private async Task WriteJson<T>(string folder, string fileName, T item) where T : notnull
    {
        await WriteJson(typeof(T), folder, fileName, item);
    }

    private async Task WriteJson(Type runtimeType, string folder, string fileName, object item)
    {
        var safeName = ToSafeFileName(fileName);
        var path = Path.Combine(folder, $"{safeName}{FileExtension}");
        Directory.CreateDirectory(folder);
        EnsureWritable(path, safeName);

        var json = JsonSerializer.Serialize(item, runtimeType, _jsonOptions);
        await File.WriteAllTextAsync(path, json);
    }
}
