using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Clients;
using RedditPodcastPoster.Tmdb.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Services;

/// <summary>
/// Option B for #1200: suggest a kind at discovery accept, never auto-apply. Known-channel auto-routing
/// is left alone (a mapped news organisation or TV show gets no TV/news/TMDB hint; since #1873 it still gets an
/// existing film on an exact title, see <c>MatchFilmsOnMappedShow</c>).
/// TMDB film hints require both a title agreement and a runtime inside
/// <see cref="CatalogueMatchScorer.GetDurationBand"/>. Catalogue matches use the same title predicate;
/// films and news reports also use the duration band when both sides have a length.
/// </summary>
public sealed class DiscoveryKindSuggester(
    ICatalogueParentLookup parentLookup,
    IPodcastRepository podcasts,
    IFilmRepository films,
    ITvShowRepository tvShows,
    INewsOrganisationRepository newsOrganisations,
    INewsReportRepository newsReports,
    ITmdbClient tmdb,
    ILogger<DiscoveryKindSuggester> logger) : IDiscoveryKindSuggester
{
    public const int TmdbCandidateLimit = 8;

        private readonly SemaphoreSlim _cacheGate = new(1, 1);

    public async Task<DiscoveryKindHold?> SuggestAsync(
        DiscoveryResult discoveryResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(discoveryResult);

        var mapped = await IsMappedToParent(discoveryResult, cancellationToken).ConfigureAwait(false);

        var query = TitleQuery(discoveryResult.EpisodeName) ?? TitleQuery(discoveryResult.ShowName);
        if (query is null)
        {
            return null;
        }

        var candidates = new List<CatalogueAuthorityCandidate>();
        IReadOnlyList<Podcast> holders = mapped
            ? []
            : await FindLivePodcastHolders(discoveryResult, cancellationToken).ConfigureAwait(false);
        var carriesFilms = AllCarryFilms(holders);

        // #1938: "Keep as podcast" for a film + podcast pair stops that film being offered again, however it matches.
        var declined = holders.SelectMany(x => x.DeclinedFilmIds ?? []).ToHashSet();
        var allFilms = await LoadFilms(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Film> offerable = declined.Count == 0
            ? allFilms
            : allFilms.Where(x => !declined.Contains(x.Id)).ToList();

        if (mapped || carriesFilms)
        {
            // #1873: a mapped show keeps its routing; only an existing film with an exact title is offered.
            // #1872: the same strict rule for a result owned by a podcast the curator flagged carriesFilms.
            // #1938: only that flagged podcast also gets a distinctive film title found inside a longer title.
            candidates.AddRange(MatchFilmsOnMappedShow(discoveryResult, offerable, allowWordMatch: carriesFilms));
            return candidates.Count == 0 ? null : Hold(discoveryResult, query, candidates);
        }

        // #1872: the flag only adds the offer above; every other result keeps the rules it had.
        candidates.AddRange(MatchFilms(query, discoveryResult.Length, offerable));

        candidates.AddRange(MatchTvShows(
            query,
            discoveryResult.ShowName,
            await LoadTvShows(cancellationToken).ConfigureAwait(false)));
        candidates.AddRange(MatchNewsReports(
            query,
            discoveryResult.Length,
            await LoadNewsReports(cancellationToken).ConfigureAwait(false)));

        if (discoveryResult.Length is { } duration && duration > TimeSpan.Zero)
        {
            var declinedTmdbIds = allFilms
                .Where(x => declined.Contains(x.Id) && x.TmdbId != null)
                .Select(x => x.TmdbId)
                .ToHashSet();
            candidates.AddRange(
                (await MatchTmdbFilms(query, duration, cancellationToken).ConfigureAwait(false))
                .Where(x => !declinedTmdbIds.Contains(x.TmdbId)));
        }

        return candidates.Count == 0 ? null : Hold(discoveryResult, query, candidates);
    }

    private DiscoveryKindHold Hold(
        DiscoveryResult discoveryResult,
        string query,
        List<CatalogueAuthorityCandidate> candidates)
    {
        var distinct = candidates
            .GroupBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        var target = TargetLabel(distinct);
        logger.LogInformation(
            "Discovery-result '{DiscoveryResultId}' has {Count} kind suggestion(s) for {Target} '{Query}'.",
            discoveryResult.Id,
            distinct.Count,
            target,
            query);
        return new DiscoveryKindHold(target, query, distinct, discoveryResult.Id);
    }

    public async Task<bool> IsOnFilmPodcastAsync(
        DiscoveryResult discoveryResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(discoveryResult);

        return !await IsMappedToParent(discoveryResult, cancellationToken).ConfigureAwait(false) &&
               AllCarryFilms(await FindLivePodcastHolders(discoveryResult, cancellationToken).ConfigureAwait(false));
    }

    private static bool AllCarryFilms(IReadOnlyList<Podcast> holders) =>
        holders.Count > 0 && holders.All(x => x.CarriesFilms == true);

    public async Task RememberKeptAsPodcastAsync(
        DiscoveryResult discoveryResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(discoveryResult);

        var hold = await SuggestAsync(discoveryResult, cancellationToken).ConfigureAwait(false);
        var filmIds = new List<Guid>();
        foreach (var candidate in hold?.Candidates ?? [])
        {
            if (DiscoveryKindKeys.TryParseFilm(candidate.Key, out var filmId))
            {
                filmIds.Add(filmId);
            }
        }

        if (filmIds.Count == 0)
        {
            return;
        }

        var holders = await FindLivePodcastHolders(discoveryResult, cancellationToken).ConfigureAwait(false);
        foreach (var holder in holders)
        {
            var podcast = await podcasts.GetPodcast(holder.Id).ConfigureAwait(false);
            if (podcast == null)
            {
                continue;
            }

            var added = filmIds.Except(podcast.DeclinedFilmIds ?? []).ToList();
            if (added.Count == 0)
            {
                continue;
            }

            podcast.DeclinedFilmIds = [.. podcast.DeclinedFilmIds ?? [], .. added];
            await podcasts.Save(podcast).ConfigureAwait(false);
            logger.LogInformation(
                "Podcast '{PodcastId}' will no longer be offered films '{FilmIds}' (kept as podcast).",
                podcast.Id,
                string.Join(",", added));
        }
    }

    /// <summary>
    /// #1872: the live podcasts holding the result, as the union across its Spotify show, Apple show and YouTube
    /// channel (main or additional). A removed podcast is not an owner.
    /// </summary>
    private async Task<IReadOnlyList<Podcast>> FindLivePodcastHolders(
        DiscoveryResult discoveryResult,
        CancellationToken cancellationToken)
    {
        var holders = new Dictionary<Guid, Podcast>();
        async Task Collect(IAsyncEnumerable<Podcast>? found)
        {
            if (found == null)
            {
                return;
            }

            await foreach (var podcast in found.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                holders[podcast.Id] = podcast;
            }
        }

        if (!string.IsNullOrWhiteSpace(discoveryResult.SpotifyId))
        {
            var spotifyId = discoveryResult.SpotifyId;
            await Collect(podcasts.GetAllBy(podcast => podcast.SpotifyId == spotifyId)).ConfigureAwait(false);
        }

        if (discoveryResult.AppleId is { } appleId)
        {
            await Collect(podcasts.GetAllBy(podcast => podcast.AppleId == appleId)).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(discoveryResult.YouTubeChannelId))
        {
            await Collect(podcasts.GetAllBy(PodcastCosmosFilters.HoldsYouTubeChannel(discoveryResult.YouTubeChannelId)))
                .ConfigureAwait(false);
        }

        return holders.Values.Where(x => !x.IsRemoved()).ToList();
    }

    private async Task<bool> IsMappedToParent(DiscoveryResult discoveryResult, CancellationToken cancellationToken)
    {
        var ids = new EpisodeUrlOwnerIds(
            discoveryResult.SpotifyId,
            discoveryResult.AppleId,
            discoveryResult.YouTubeChannelId);
        if (ids.IsEmpty)
        {
            return false;
        }

        var parent = await parentLookup.FindByOwner(ids).ConfigureAwait(false);
        return parent != null && !parent.Parent.IsRemoved();
    }

    private IReadOnlyList<Film>? _films;
    private IReadOnlyList<TvShow>? _tvShows;
    private IReadOnlyList<(NewsOrganisation Org, NewsReport Report)>? _newsReports;

    /// <summary>Each collection loads on first use, so a mapped result (#1873) reads only the films.</summary>
    private async Task<IReadOnlyList<Film>> LoadFilms(CancellationToken cancellationToken)
    {
        if (_films != null)
        {
            return _films;
        }

        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_films != null)
            {
                return _films;
            }

            var filmList = new List<Film>();
            await foreach (var film in films.GetAll().WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (!film.IsRemoved())
                {
                    filmList.Add(film);
                }
            }

            _films = filmList;
            return _films;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private async Task<IReadOnlyList<TvShow>> LoadTvShows(CancellationToken cancellationToken)
    {
        if (_tvShows != null)
        {
            return _tvShows;
        }

        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_tvShows != null)
            {
                return _tvShows;
            }

            var showList = new List<TvShow>();
            await foreach (var show in tvShows.GetAll().WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (!show.IsRemoved())
                {
                    showList.Add(show);
                }
            }

            _tvShows = showList;
            return _tvShows;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private async Task<IReadOnlyList<(NewsOrganisation Org, NewsReport Report)>> LoadNewsReports(
        CancellationToken cancellationToken)
    {
        if (_newsReports != null)
        {
            return _newsReports;
        }

        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_newsReports != null)
            {
                return _newsReports;
            }

            var reports = new List<(NewsOrganisation Org, NewsReport Report)>();
            await foreach (var org in newsOrganisations.GetAll().WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                if (org.IsRemoved())
                {
                    continue;
                }

                await foreach (var report in newsReports.GetByNewsOrganisationId(org.Id)
                                   .WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    if (!report.IsRemoved() && report.ParentRemoved != true)
                    {
                        reports.Add((org, report));
                    }
                }
            }

            _newsReports = reports;
            return _newsReports;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private static IEnumerable<CatalogueAuthorityCandidate> MatchFilms(
        string query,
        TimeSpan? duration,
        IReadOnlyList<Film> catalogue)
    {
        foreach (var film in catalogue)
        {
            if (!TitlesAgree(query, film.Name) &&
                (film.AlternativeTitles is null || film.AlternativeTitles.TrueForAll(t => !TitlesAgree(query, t))))
            {
                continue;
            }

            if (!DurationAgrees(duration, film.Length))
            {
                continue;
            }

            yield return new CatalogueAuthorityCandidate(
                DiscoveryKindKeys.Film(film.Id),
                film.Name,
                YearOf(film.Release),
                CatalogueAuthorityCandidate.FilmKind,
                DiscoveryKindKeys.CatalogueSource,
                film.TmdbId,
                null);
        }
    }

    /// <summary>
    /// #1873: the stricter film rule for a result whose show is already mapped to a catalogue parent. A review,
    /// commentary or reaction episode often shares a film's title, so the title must equal the film's name or an
    /// alternative title once folded (no word-bounded run, so "Faith" never matches "Fe" and a short AKA cannot
    /// pad a longer title), the runtime must sit inside the duration band when both are known, a year written
    /// after the title must equal the film's release year, and the result must not predate the film. The
    /// candidate carries the film's release year so the curator sees it. Residual risk: a same-title,
    /// film-length, no-year episode is still offered; it is only a candidate and is never pre-selected.
    /// </summary>
    /// <remarks>
    /// #1938: with <paramref name="allowWordMatch"/> (a podcast flagged <c>carriesFilms</c>), a distinctive film
    /// title found as whole words inside a longer title is offered too, after any exact match. A one-word title
    /// is never offered that way. The duration and year rules are the same for both.
    /// </remarks>
    private static IEnumerable<CatalogueAuthorityCandidate> MatchFilmsOnMappedShow(
        DiscoveryResult discoveryResult,
        IReadOnlyList<Film> catalogue,
        bool allowWordMatch)
    {
        var normalised = EpisodeTitleMatch.Normalise(discoveryResult.EpisodeName);
        var titleYear = TrailingYear(normalised);
        var folded = FoldTitle(TitleQuery(discoveryResult.EpisodeName));
        if (folded.Length == 0)
        {
            yield break;
        }

        var resultYear = discoveryResult.Released == default ? (int?)null : discoveryResult.Released.Year;
        var resultWords = $" {FoldWholeWords(TitleQuery(discoveryResult.EpisodeName))} ";
        var exactMatches = new List<CatalogueAuthorityCandidate>();
        var wordMatches = new List<CatalogueAuthorityCandidate>();
        foreach (var film in catalogue)
        {
            string[] titles = [film.Name, .. film.AlternativeTitles ?? []];
            var exact = titles.Any(t => FoldTitle(TitleQuery(t)) == folded);
            var insideTitle = !exact && allowWordMatch && titles.Any(t => IsWordMatch(resultWords, t));
            if ((!exact && !insideTitle) || !DurationAgrees(discoveryResult.Length, film.Length))
            {
                continue;
            }

            var filmYear = YearOf(film.Release);
            if (filmYear is { } year &&
                ((titleYear is { } written && written != year) || (resultYear is { } released && released < year)))
            {
                continue;
            }

            (exact ? exactMatches : wordMatches).Add(new CatalogueAuthorityCandidate(
                DiscoveryKindKeys.Film(film.Id),
                film.Name,
                filmYear,
                CatalogueAuthorityCandidate.FilmKind,
                DiscoveryKindKeys.CatalogueSource,
                film.TmdbId,
                null));
        }

        foreach (var candidate in exactMatches.Concat(wordMatches))
        {
            yield return candidate;
        }
    }

    /// <summary>
    /// #1938: <paramref name="filmTitle"/> has at least two words with a letter in them (a leading article does
    /// not count) and appears as whole words inside <paramref name="paddedResultWords"/>.
    /// </summary>
    private static bool IsWordMatch(string paddedResultWords, string filmTitle) =>
        HasTwoWords(filmTitle) &&
        paddedResultWords.Contains($" {FoldWholeWords(TitleQuery(filmTitle))} ", StringComparison.Ordinal);

    /// <summary>At least two words with a letter in them; a leading article does not count.</summary>
    private static bool HasTwoWords(string? title) =>
        WithoutLeadingArticle(FoldWholeWords(TitleQuery(title)))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Count(word => word.Any(char.IsLetter)) >= 2;

    /// <summary>
    /// #2204: <see cref="TitlesAgree"/> for the name of a TV show or news report. Unless the two are the same apart
    /// from a leading article, the one inside the other needs two words, so "Explained" is not found in every title
    /// with that word.
    /// </summary>
    private static bool NameAgrees(string query, string name)
    {
        if (!TitlesAgree(query, name))
        {
            return false;
        }

        var left = WithoutLeadingArticle(FoldTitle(TitleQuery(query)));
        var right = WithoutLeadingArticle(FoldTitle(TitleQuery(name)));
        return left == right || HasTwoWords(left.Length <= right.Length ? query : name);
    }

    /// <summary>
    /// <see cref="FoldTitle"/>, except that an apostrophe or hyphen between two letters or digits stays inside the
    /// word, so a title is not found inside a possessive ("Holy Hell's") or a compound ("Hell-raising").
    /// </summary>
    private static string FoldWholeWords(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(title.Length);
        var pendingSpace = false;
        for (var i = 0; i < title.Length; i++)
        {
            var ch = title[i];
            var joiner = ch is '\'' or '\u2019' or '-' or '\u2010' or '\u2011' &&
                         i > 0 && i < title.Length - 1 &&
                         char.IsLetterOrDigit(title[i - 1]) && char.IsLetterOrDigit(title[i + 1]);
            if (char.IsLetterOrDigit(ch) || joiner)
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(ch == '\u2019' ? '\'' : char.ToLowerInvariant(ch));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    internal static int? TrailingYear(string title)
    {
        if (title.Length < 7 || title[^1] != ')')
        {
            return null;
        }

        var open = title.LastIndexOf(" (", StringComparison.Ordinal);
        if (open < 0 || title.Length - open != 7)
        {
            return null;
        }

        return int.TryParse(title.AsSpan(open + 2, 4), out var year) && year > 0 ? year : null;
    }

    private static IEnumerable<CatalogueAuthorityCandidate> MatchTvShows(
        string query,
        string? showName,
        IReadOnlyList<TvShow> catalogue)
    {
        var showQuery = TitleQuery(showName) ?? query;
        foreach (var show in catalogue)
        {
            if (!NameAgrees(query, show.Name) && !NameAgrees(showQuery, show.Name))
            {
                continue;
            }

            yield return new CatalogueAuthorityCandidate(
                DiscoveryKindKeys.TvShow(show.Id),
                show.Name,
                null,
                CatalogueAuthorityCandidate.TvShowKind,
                DiscoveryKindKeys.CatalogueSource,
                show.TmdbId,
                show.TvdbId);
        }
    }

    private static IEnumerable<CatalogueAuthorityCandidate> MatchNewsReports(
        string query,
        TimeSpan? duration,
        IReadOnlyList<(NewsOrganisation Org, NewsReport Report)> catalogue)
    {
        foreach (var (org, report) in catalogue)
        {
            if (!NameAgrees(query, report.Title))
            {
                continue;
            }

            if (!DurationAgrees(duration, report.Length))
            {
                continue;
            }

            yield return new CatalogueAuthorityCandidate(
                DiscoveryKindKeys.NewsReport(org.Id, report.Id),
                report.Title,
                YearOf(report.Release),
                SubmitClassification.NewsReport,
                DiscoveryKindKeys.CatalogueSource,
                null,
                null,
                Description: org.Name);
        }
    }

    private async Task<IReadOnlyList<CatalogueAuthorityCandidate>> MatchTmdbFilms(
        string query,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TmdbSearchHit> hits;
        try
        {
            hits = await tmdb.SearchMoviesAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "TMDB movie search failed for discovery kind hint. query={Query}", query);
            return [];
        }

        if (hits is null || hits.Count == 0)
        {
            return [];
        }

        var agreed = hits.Where(hit => TitlesAgree(query, hit.Name) || TitlesAgree(query, hit.OriginalName))
            .Take(TmdbCandidateLimit)
            .ToList();
        if (agreed.Count == 0)
        {
            return [];
        }

        var matched = new List<CatalogueAuthorityCandidate>();
        foreach (var hit in agreed)
        {
            TmdbMovieMetadata? meta;
            try
            {
                meta = await tmdb.GetMovieMetadataAsync(hit.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(
                    exception,
                    "TMDB movie metadata failed for discovery kind hint. query={Query} tmdbId={TmdbId}",
                    query,
                    hit.Id);
                continue;
            }

            if (meta?.RuntimeMinutes is not > 0)
            {
                continue;
            }

            var runtime = TimeSpan.FromMinutes(meta.RuntimeMinutes.Value);
            if (!DurationAgrees(duration, runtime))
            {
                continue;
            }

            matched.Add(new CatalogueAuthorityCandidate(
                CatalogueAuthorityCandidate.TmdbKey(hit.Id),
                meta.Title,
                meta.ReleaseDate?.Year ?? hit.Year,
                CatalogueAuthorityCandidate.FilmKind,
                CatalogueAuthorityCandidate.TmdbSource,
                hit.Id,
                null,
                PageUrl: new Uri($"https://www.themoviedb.org/movie/{hit.Id}"),
                ThumbnailUrl: TmdbImage.Poster(hit.PosterPath),
                Description: meta.Overview));
        }

        return matched;
    }

    /// <summary>
    /// When both sides have a length, they must sit inside the catalogue duration band (five minutes, or 10% of
    /// the shorter title). When either side lacks a length, a title match is still enough for a catalogue item
    /// (TV shows have no runtime) but not for a TMDB film, which is only offered when both runtimes are known.
    /// </summary>
    internal static bool DurationAgrees(TimeSpan? left, TimeSpan? right)
    {
        if (left is not { } leftLength || right is not { } rightLength ||
            leftLength <= TimeSpan.Zero || rightLength <= TimeSpan.Zero)
        {
            return true;
        }

        var delta = leftLength > rightLength ? leftLength - rightLength : rightLength - leftLength;
        return delta < CatalogueMatchScorer.GetDurationBand(leftLength, rightLength);
    }

    internal static string? TitleQuery(string? name)
    {
        var normalised = EpisodeTitleMatch.Normalise(name);
        if (normalised.Length == 0)
        {
            return null;
        }

        return StripTrailingYear(normalised);
    }

    /// <summary>
    /// Titles agree when the folded forms are equal, or when the shorter is a word-bounded run inside
    /// the longer and is at least <see cref="MinWordBoundedTitleLength"/> characters. Folding is
    /// case-insensitive and strips punctuation. A short title such as "Cult" only matches that exact title.
    /// A leading article does not count towards the length, so "The Cult" (an AKA of The Manson Massacre)
    /// does not match "Escaping Rama (Part 3): Life After The Cult" (#1457).
    /// </summary>
    internal const int MinWordBoundedTitleLength = 8;

    internal static bool TitlesAgree(string? query, string? hitName)
    {
        var left = FoldTitle(TitleQuery(query));
        var right = FoldTitle(TitleQuery(hitName));
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        if (left == right)
        {
            return true;
        }

        var shorter = left.Length <= right.Length ? left : right;
        var longer = left.Length <= right.Length ? right : left;
        if (WithoutLeadingArticle(shorter).Length < MinWordBoundedTitleLength)
        {
            return false;
        }

        return $" {longer} ".Contains($" {shorter} ", StringComparison.Ordinal);
    }

    private static readonly string[] LeadingArticles = ["the ", "a ", "an "];

    /// <summary>Drops one leading English article from a folded title, so it cannot pad a short title.</summary>
    internal static string WithoutLeadingArticle(string folded)
    {
        foreach (var article in LeadingArticles)
        {
            if (folded.StartsWith(article, StringComparison.Ordinal))
            {
                return folded[article.Length..];
            }
        }

        return folded;
    }

    internal static string FoldTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(title.Length);
        var pendingSpace = false;
        foreach (var ch in title)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(ch));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    private static string StripTrailingYear(string title)
    {
        if (title.Length < 7 || title[^1] != ')')
        {
            return title;
        }

        var open = title.LastIndexOf(" (", StringComparison.Ordinal);
        if (open < 0 || title.Length - open != 7)
        {
            return title;
        }

        var year = title.AsSpan(open + 2, 4);
        foreach (var ch in year)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return title;
            }
        }

        return title[..open].TrimEnd();
    }

    private static int? YearOf(CatalogueRelease? release) => release is null ? null : release.ToSortUtc().Year;

    private static string TargetLabel(IReadOnlyList<CatalogueAuthorityCandidate> candidates)
    {
        var kinds = candidates.Select(c => c.Kind).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (kinds.Count != 1)
        {
            return "catalogue";
        }

        return kinds[0] switch
        {
            CatalogueAuthorityCandidate.FilmKind => "film",
            CatalogueAuthorityCandidate.TvShowKind => "TV show",
            SubmitClassification.NewsReport => "news report",
            _ => "catalogue"
        };
    }

}