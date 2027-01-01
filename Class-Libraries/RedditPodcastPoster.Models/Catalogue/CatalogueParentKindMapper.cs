using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Maps a Podcast (+ episodes) onto a TvShow or NewsOrganisation parent,
/// or a one-off episode onto a Film (no parent). Parent id is the podcast id;
/// each playable keeps its episode id. Film is never a parent.
/// TV and News parents keep the podcast's discovery settings (<see cref="CatalogueIndexingSource"/>)
/// so the hourly indexer can keep finding new playables. A news organisation is saved with bypass-short-episode
/// checking and always-promote-as-hero on (<see cref="CatalogueIndexingSource.ApplyNewsOrganisationCreationDefaults"/>).
/// </summary>
public static class CatalogueParentKindMapper
{
    public static TvShow ToTvShow(Podcast podcast)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        var showName = ParentName(podcast);
        var show = new TvShow(showName)
        {
            Id = podcast.Id
        };
        CopyPublisher(podcast, show);
        show.Name = showName;
        show.FileKey = FileKeyFactory.GetTvShowFileKey(showName, podcast.Id, podcast.FileKey);
        show.ModelType = ModelType.TvShow;
        show.Indexing = CatalogueIndexingSource.FromPodcast(podcast);
        return show;
    }

    public static NewsOrganisation ToNewsOrganisation(Podcast podcast)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        var organisationName = ParentName(podcast);
        var organisation = new NewsOrganisation(organisationName)
        {
            Id = podcast.Id
        };
        CopyPublisher(podcast, organisation);
        organisation.Name = organisationName;
        organisation.FileKey =
            FileKeyFactory.GetNewsOrganisationFileKey(organisationName, podcast.Id, podcast.FileKey);
        organisation.ModelType = ModelType.NewsOrganisation;
        // A transfer to news saves the news defaults (bypass short, always promote as hero) on, whatever the podcast had.
        organisation.Indexing = CatalogueIndexingSource.ApplyNewsOrganisationCreationDefaults(
            CatalogueIndexingSource.FromPodcast(podcast));
        return organisation;
    }

    /// <summary>
    /// A TV show or news organisation keeps the podcast's own name (trimmed). No curator rename map
    /// applies: the migration-era name lists were retired (#1359).
    /// </summary>
    public static string ParentName(PodcastBase podcast)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        return podcast.Name?.Trim() ?? string.Empty;
    }

    public static TvShowEpisode ToTvShowEpisode(Episode episode, TvShow tvShow)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(tvShow);
        var playable = new TvShowEpisode(episode.Title)
        {
            Id = episode.Id
        };
        CopyPlayable(episode, playable);
        playable.YouTubeId = EpisodeServicePresence.CatalogueYouTubeIdForCreate(episode);
        playable.SetTvShowProperties(tvShow);
        playable.ModelType = ModelType.TvShowEpisode;
        return playable;
    }

    /// <summary>
    /// A news report moved to a TV show (#1368): same id, playable fields copied as for an episode, the show's
    /// denormalised fields set. A news report has Services only, so its compact YouTube id is copied as is.
    /// </summary>
    public static TvShowEpisode ToTvShowEpisode(NewsReport report, TvShow tvShow)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(tvShow);
        var playable = new TvShowEpisode(report.Title)
        {
            Id = report.Id
        };
        CopyPlayable(report, playable);
        playable.SetTvShowProperties(tvShow);
        playable.ModelType = ModelType.TvShowEpisode;
        return playable;
    }

    /// <summary>
    /// One-off film: keep the episode id (playable identity). Name and description
    /// come from the episode; publisher social fields come from the podcast.
    /// </summary>
    public static Film ToFilm(Podcast podcast, Episode episode)
    {
        ArgumentNullException.ThrowIfNull(podcast);
        ArgumentNullException.ThrowIfNull(episode);
        return ToFilm(podcast, episode, EpisodeServicePresence.CatalogueYouTubeIdForCreate(episode));
    }

    /// <summary>
    /// A news report moved to a film (#1368), the same way as <see cref="ToFilm(Podcast, Episode)"/>: keep the report
    /// id; name and description come from the report; publisher social fields come from the news organisation. A news
    /// report has Services only, so its compact YouTube id is copied as is.
    /// </summary>
    public static Film ToFilm(NewsOrganisation organisation, NewsReport report)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        ArgumentNullException.ThrowIfNull(report);
        return ToFilm(organisation, report, report.YouTubeId);
    }

    private static Film ToFilm(Publisher publisher, Playable playable, string? youTubeId)
    {
        var film = new Film(playable.Title)
        {
            Id = playable.Id
        };
        CopyPublisher(publisher, film);
        film.Name = playable.Title;
        film.Description = playable.Description;
        film.Language = playable.Language;
        film.SearchTerms = playable.SearchTerms;
        film.HashTag = playable.HashTag ?? publisher.HashTag;
        film.FileKey = FileKeyFactory.GetFilmFileKey(playable.Title, playable.Id);
        film.ModelType = ModelType.Film;
        film.SetRelease(playable.Release);
        film.Length = playable.Length;
        film.Explicit = playable.Explicit;
        film.Posted = playable.Posted;
        film.OldTweeted = playable.OldTweeted;
        film.TweetPost = playable.TweetPost;
        film.TweetSkipReason = playable.TweetSkipReason;
        film.OldBlueskyPosted = playable.OldBlueskyPosted;
        film.BlueskyPost = playable.BlueskyPost;
        film.Ignored = playable.Ignored;
        film.Subjects = [.. playable.Subjects];
        film.RemovedSubjects = [.. playable.RemovedSubjects];
        film.Matches = playable.Matches.Select(CloneMatch).ToList();
        film.Services = CloneServices(playable.Services);
        film.YouTubeId = string.IsNullOrWhiteSpace(youTubeId) ? null : youTubeId;
        film.Guests = CloneArray(playable.Guests);
        film.Created = playable.Created;
        // The source item's _ts: a move pushes this object to D1 before it is read back, and D1 drops an upsert
        // older than the row it replaces (#2132). Cosmos sets its own _ts on save.
        film.Timestamp = playable.Timestamp;
        return film;
    }

    public static NewsReport ToNewsReport(Episode episode, NewsOrganisation organisation)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(organisation);
        var playable = new NewsReport(episode.Title)
        {
            Id = episode.Id
        };
        CopyPlayable(episode, playable);
        playable.YouTubeId = EpisodeServicePresence.CatalogueYouTubeIdForCreate(episode);
        playable.SetNewsOrganisationProperties(organisation);
        playable.ModelType = ModelType.NewsReport;
        return playable;
    }

    /// <summary>
    /// A report created under a news show (#1616): same playable copy as for an organisation, then the show's
    /// denormalised pair. The owning organisation comes from <paramref name="show"/> so a report always has
    /// both <c>newsOrganisationId</c> (from the show) and <c>newsShowId</c>. <paramref name="organisationName"/> is the
    /// live organisation's name when the caller holds it; it wins over the show's denormalised copy, which a
    /// rename may not have reached (#1650).
    /// </summary>
    public static NewsReport ToNewsReport(
        Episode episode, NewsShow show, bool? organisationRemoved = null, string? organisationName = null)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(show);
        var playable = new NewsReport(episode.Title)
        {
            Id = episode.Id
        };
        CopyPlayable(episode, playable);
        playable.YouTubeId = EpisodeServicePresence.CatalogueYouTubeIdForCreate(episode);
        playable.NewsOrganisationId = show.NewsOrganisationId;
        var outlet = new[] { organisationName, show.NewsOrganisationName }
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        playable.NewsOrganisationName = (outlet ?? string.Empty).Trim();
        playable.SetNewsShowProperties(show, organisationRemoved);
        playable.ModelType = ModelType.NewsReport;
        return playable;
    }

    /// <summary>
    /// A TV episode migrated into a news show (#1616, Panorama path): same id, playable fields copied as for an
    /// episode, the owning organisation (from the show) and the show's denormalised fields set. A TV episode
    /// has Services only, so its compact YouTube id is copied as is.
    /// </summary>
    public static NewsReport ToNewsReport(TvShowEpisode episode, NewsShow show, bool? organisationRemoved = null)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(show);
        var playable = new NewsReport(episode.Title)
        {
            Id = episode.Id
        };
        CopyPlayable(episode, playable);
        playable.YouTubeId = episode.YouTubeId;
        playable.NewsOrganisationId = show.NewsOrganisationId;
        playable.NewsOrganisationName = (show.NewsOrganisationName ?? string.Empty).Trim();
        playable.SetNewsShowProperties(show, organisationRemoved);
        playable.ModelType = ModelType.NewsReport;
        return playable;
    }

    /// <summary>
    /// Read-only social-post projection of a TV episode: the show stands in for the podcast.
    /// Never save the projection; posted state is written back to the TV episode.
    /// </summary>
    public static PodcastEpisode ToPostProjection(TvShowEpisode playable, TvShow tvShow) =>
        ProjectParent(playable, tvShow, nameof(ContentKinds.ContentKind.TvShowEpisode));

    /// <summary>Read-only social-post projection of a news report: the organisation stands in for the podcast.</summary>
    public static PodcastEpisode ToPostProjection(NewsReport playable, NewsOrganisation organisation) =>
        ProjectParent(playable, organisation, nameof(ContentKinds.ContentKind.NewsReport));

    /// <summary>
    /// Read-only social-post projection of a news report under a show: the show stands in for the podcast, and
    /// <see cref="PodcastEpisode.NewsOrganisationName"/> carries the owning outlet for the nested site path
    /// <c>/news/{outlet}/{show}/{id}</c> (RPP #1652). <paramref name="organisationName"/> is the live organisation's
    /// name when the caller has loaded it; otherwise the report's, then the show's, denormalised outlet name.
    /// </summary>
    public static PodcastEpisode ToPostProjection(NewsReport playable, NewsShow show, string? organisationName = null)
    {
        var projection = ProjectParent(playable, show, nameof(ContentKinds.ContentKind.NewsReport));
        var outlet = new[] { organisationName, playable.NewsOrganisationName, show.NewsOrganisationName }
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        return projection with { NewsOrganisationName = outlet?.Trim() ?? string.Empty };
    }

    /// <summary>
    /// Read-only social-post projection of a film. A film has no parent, so the film's own
    /// publisher fields (handles, hashtags) stand in for the podcast and its name is the title.
    /// </summary>
    public static PodcastEpisode ToPostProjection(Film film)
    {
        ArgumentNullException.ThrowIfNull(film);
        var podcast = new Podcast { Id = film.Id };
        CopyPublisher(film, podcast);
        var episode = new Episode
        {
            Id = film.Id,
            Title = film.Name,
            Description = film.Description,
            Length = film.Length,
            Explicit = film.Explicit,
            Posted = film.Posted,
            OldTweeted = film.OldTweeted,
            TweetPost = film.TweetPost,
            TweetSkipReason = film.TweetSkipReason,
            OldBlueskyPosted = film.OldBlueskyPosted,
            BlueskyPost = film.BlueskyPost,
            Ignored = film.Ignored,
            Removed = film.IsRemoved(),
            Language = film.Language,
            Subjects = [.. film.Subjects],
            RemovedSubjects = [.. film.RemovedSubjects],
            Matches = film.Matches.Select(CloneMatch).ToList(),
            SearchTerms = film.SearchTerms,
            HashTag = film.HashTag,
            Services = CloneServices(film.Services),
            Guests = CloneArray(film.Guests),
            Created = film.Created
        };
        episode.SetRelease(film.Release);
        episode.SetPodcastProperties(podcast);
        return new PodcastEpisode(podcast, episode) { ContentKind = nameof(ContentKinds.ContentKind.Film) };
    }

    private static PodcastEpisode ProjectParent(Playable playable, Publisher parent, string contentKind)
    {
        ArgumentNullException.ThrowIfNull(playable);
        ArgumentNullException.ThrowIfNull(parent);
        // Indexing carries YouTube delay, release authority and audio/YouTube ids so social readiness
        // matches podcast episodes (IPodcastEpisodeFilter / IsDelayedYouTubePublishing).
        var podcast = ToProjectionPodcast(parent);
        var episode = new Episode { Id = playable.Id };
        CopyPlayable(playable, episode);
        episode.SetPodcastProperties(podcast);
        return new PodcastEpisode(podcast, episode) { ContentKind = contentKind };
    }

    /// <summary>
    /// Unsaved podcast for social-post templates and readiness: publisher fields plus the parent's
    /// <see cref="CatalogueIndexingSource"/> via <see cref="CatalogueIndexingSource.ToTransientPodcast"/>.
    /// </summary>
    private static Podcast ToProjectionPodcast(Publisher parent)
    {
        var indexing = parent switch
        {
            TvShow show => show.Indexing,
            NewsOrganisation organisation => organisation.Indexing,
            NewsShow show => show.Indexing,
            _ => null
        } ?? new CatalogueIndexingSource();
        return indexing.ToTransientPodcast(parent);
    }

    private static void CopyPublisher(Publisher source, Publisher target)
    {
        target.Name = source.Name;
        target.Description = source.Description;
        target.LatestReleased = source.LatestReleased;
        target.Language = source.Language;
        target.LastIndexed = source.LastIndexed;
        target.Removed = source.Removed;
        target.IndexRemoved = source.IndexRemoved;
        target.PublisherName = source.PublisherName;
        target.TwitterHandle = source.TwitterHandle;
        target.BlueskyHandle = source.BlueskyHandle;
        target.HashTag = source.HashTag;
        target.EnrichmentHashTags = CloneArray(source.EnrichmentHashTags);
        target.IgnoredAssociatedSubjects = CloneArray(source.IgnoredAssociatedSubjects);
        target.IgnoredSubjects = CloneArray(source.IgnoredSubjects);
        target.DefaultSubject = source.DefaultSubject;
        target.SearchTerms = source.SearchTerms;
        target.KnownTerms = CloneArray(source.KnownTerms);
    }

    private static void CopyPlayable(Playable source, Playable target)
    {
        // See ToFilm: a moved item keeps the source _ts until Cosmos sets its own.
        target.Timestamp = source.Timestamp;
        target.Created = source.Created;
        target.Title = source.Title;
        target.Description = source.Description;
        target.SetRelease(source.Release);
        target.Length = source.Length;
        target.Explicit = source.Explicit;
        target.Posted = source.Posted;
        target.OldTweeted = source.OldTweeted;
        target.TweetPost = source.TweetPost;
        target.TweetSkipReason = source.TweetSkipReason;
        target.OldBlueskyPosted = source.OldBlueskyPosted;
        target.BlueskyPost = source.BlueskyPost;
        target.Ignored = source.Ignored;
        target.Removed = source.Removed;
        target.Language = source.Language;
        target.Subjects = [.. source.Subjects];
        target.RemovedSubjects = [.. source.RemovedSubjects];
        target.Matches = source.Matches.Select(CloneMatch).ToList();
        target.SearchTerms = source.SearchTerms;
        target.HashTag = source.HashTag;
        target.PublisherSearchTerms = source.PublisherSearchTerms;
        target.PublisherLanguage = source.PublisherLanguage;
        target.ParentMetadataVersion = source.ParentMetadataVersion;
        target.ParentRemoved = source.ParentRemoved;
        target.Services = CloneServices(source.Services);
        target.Guests = CloneArray(source.Guests);
        CopyCatalogueYouTubeId(source, target);
    }

    private static void CopyCatalogueYouTubeId(Playable source, Playable target)
    {
        if (source is not ICatalogueYouTubeItem from || target is not ICatalogueYouTubeItem to)
        {
            return;
        }

        to.YouTubeId = string.IsNullOrWhiteSpace(from.YouTubeId) ? null : from.YouTubeId;
    }

    private static string[]? CloneArray(string[]? values) =>
        values is null ? null : [.. values];

    private static PlayableSubjectMatch CloneMatch(PlayableSubjectMatch match) => match.Clone();

    private static Dictionary<string, ServiceLink>? CloneServices(Dictionary<string, ServiceLink>? services) =>
        ServiceLinkMap.CloneWithoutNulls(services);
}
