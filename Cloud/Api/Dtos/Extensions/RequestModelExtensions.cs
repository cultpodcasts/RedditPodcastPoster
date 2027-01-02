using Api.Dtos.Mapping;

namespace Api.Dtos.Extensions;

public static class RequestModelExtensions
{
    public static Models.PersonChangeRequest ToModel(this PersonChangeRequest request) => new()
    {
        Id = request.Id,
        Name = request.Name,
        SortName = request.SortName,
        IsOrganization = request.IsOrganization,
        Aliases = request.Aliases,
        TwitterHandle = request.TwitterHandle,
        BlueskyHandle = request.BlueskyHandle
    };

    public static Models.EpisodeChangeRequest ToModel(this EpisodeChangeRequest request) => new()
    {
        Title = request.Title,
        Description = request.Description,
        Posted = request.Posted,
        Tweeted = request.Tweeted,
        BlueskyPosted = request.BlueskyPosted,
        UnBluesky = request.UnBluesky,
        MarkUnTweeted = request.MarkUnTweeted,
        Ignored = request.Ignored,
        Removed = request.Removed,
        ApprovalDecision = request.ApprovalDecision,
        Explicit = request.Explicit,
        Release = request.Release,
        Duration = request.Duration,
        Urls = request.Urls,
        Images = request.Images,
        Services = request.Services,
        AdditionalYouTube = ToYouTubeAlternateChanges(request.AdditionalYouTube),
        ExpectedAdditionalYouTubeIds = request.ExpectedAdditionalYouTubeIds,
        PromoteYouTubeId = request.PromoteYouTubeId,
        Subjects = request.Subjects,
        SearchTerms = request.SearchTerms,
        HashTag = request.HashTag,
        Language = request.Language,
        Guests = request.Guests
    };

    public static Models.EpisodePublishRequest ToModel(this EpisodePublishRequest request) => new()
    {
        Post = request.Post,
        Tweet = request.Tweet,
        BlueskyPost = request.BlueskyPost,
        CountsTowardsDailyLimit = request.CountsTowardsDailyLimit
    };

    public static Models.PodcastChangeRequest ToModel(this PodcastChangeRequest request) => new()
    {
        Id = request.Id,
        Name = request.Name,
        Language = request.Language,
        Removed = request.Removed,
        SearchTerms = request.SearchTerms,
        IndexAllEpisodes = request.IndexAllEpisodes,
        BypassShortEpisodeChecking = request.BypassShortEpisodeChecking,
        AlwaysPromoteAsHero = request.AlwaysPromoteAsHero,
        CarriesFilms = request.CarriesFilms,
        DeclinedFilmIds = request.DeclinedFilmIds,
        IndexRemoved = request.IndexRemoved,
        ReleaseAuthority = request.ReleaseAuthority.ToDomain(),
        UnsetReleaseAuthority = request.UnsetReleaseAuthority,
        PrimaryPostService = request.PrimaryPostService.ToDomain(),
        UnsetPrimaryPostService = request.UnsetPrimaryPostService,
        SpotifyId = request.SpotifyId,
        AppleId = request.AppleId,
        NullAppleId = request.NullAppleId,
        BbcSoundsBrandPid = request.BbcSoundsBrandPid,
        YouTubePublishingDelayTimeSpan = request.YouTubePublishingDelayTimeSpan,
        SkipEnrichingFromYouTube = request.SkipEnrichingFromYouTube,
        TwitterHandle = request.TwitterHandle,
        BlueskyHandle = request.BlueskyHandle,
        EnrichmentHashTags = request.EnrichmentHashTags,
        HashTag = request.HashTag,
        TitleRegex = request.TitleRegex,
        DescriptionRegex = request.DescriptionRegex,
        EpisodeMatchRegex = request.EpisodeMatchRegex,
        EpisodeIncludeTitleRegex = request.EpisodeIncludeTitleRegex,
        DefaultSubject = request.DefaultSubject,
        IgnoreAllEpisodes = request.IgnoreAllEpisodes,
        YouTubeChannelId = request.YouTubeChannelId,
        YouTubePlaylistId = request.YouTubePlaylistId,
        AdditionalYouTubeChannels = request.AdditionalYouTubeChannels?
            .Select(x => new Models.AdditionalYouTubeChannelChange(x?.YouTubeChannelId, x?.YouTubePlaylistId))
            .ToArray(),
        AdditionalYouTubeChannelIds = request.AdditionalYouTubeChannelIds?.ToArray(),
        ClearYouTubeIndexingHints = request.ClearYouTubeIndexingHints,
        IgnoredAssociatedSubjects = request.IgnoredAssociatedSubjects,
        IgnoredSubjects = request.IgnoredSubjects,
        KnownTerms = request.KnownTerms,
        MinimumDuration = request.MinimumDuration
    };

    public static Models.PodcastKindTransferRequest ToModel(this PodcastKindTransferRequest request) => new()
    {
        TargetKind = request.TargetKind
    };

    public static Models.SubjectChangeRequest ToModel(this SubjectChangeRequest request) => new()
    {
        Id = request.Id,
        Aliases = request.Aliases,
        AssociatedSubjects = request.AssociatedSubjects,
        Name = request.Name,
        EnrichmentHashTags = request.EnrichmentHashTags,
        HashTag = request.HashTag,
        RedditFlairTemplateId = request.RedditFlairTemplateId,
        RedditFlareText = request.RedditFlareText,
        SubjectType = request.SubjectType,
        KnownTerms = request.KnownTerms
    };

    public static Models.FilmChangeRequest ToModel(this FilmChangeRequest request) =>
        request.CopyPublisherFieldsTo(new Models.FilmChangeRequest
        {
            ImdbId = request.ImdbId,
            TmdbId = request.TmdbId,
            Services = request.Services,
            Trailers = request.Trailers?.Select(trailer => new Models.FilmTrailerChange(trailer.Id, trailer.Title)).ToArray(),
            ExpectedTrailerIds = request.ExpectedTrailerIds,
            AdditionalYouTube = ToYouTubeAlternateChanges(request.AdditionalYouTube),
            ExpectedAdditionalYouTubeIds = request.ExpectedAdditionalYouTubeIds,
            PromoteYouTubeId = request.PromoteYouTubeId,
            Release = request.Release,
            Duration = request.Duration,
            Explicit = request.Explicit,
            Ignored = request.Ignored,
            Posted = request.Posted,
            Tweeted = request.Tweeted,
            BlueskyPosted = request.BlueskyPosted,
            UnBluesky = request.UnBluesky,
            MarkUnTweeted = request.MarkUnTweeted,
            Subjects = request.Subjects,
            Guests = request.Guests,
            AlternativeTitles = request.AlternativeTitles,
            Image = request.Image
        });

    public static Models.TvShowChangeRequest ToModel(this TvShowChangeRequest request) =>
        request.CopyServiceIdsTo(request.CopyPublisherFieldsTo(new Models.TvShowChangeRequest
        {
            ImdbId = request.ImdbId,
            TvdbId = request.TvdbId,
            TmdbId = request.TmdbId,
            Services = request.Services,
            Trailers = request.Trailers?
                .Select(trailer => new Models.TvShowTrailerChange(trailer.Id, trailer.Title))
                .ToArray(),
            ExpectedTrailerIds = request.ExpectedTrailerIds
        }));

    public static Models.TvShowEpisodeChangeRequest ToModel(this TvShowEpisodeChangeRequest request) =>
        request.CopyPlayableFieldsTo(new Models.TvShowEpisodeChangeRequest
        {
            ImdbId = request.ImdbId,
            TvdbId = request.TvdbId,
            TmdbId = request.TmdbId
        });

    public static Models.NewsOrganisationChangeRequest ToModel(this NewsOrganisationChangeRequest request) =>
        request.CopyServiceIdsTo(request.CopyPublisherFieldsTo(new Models.NewsOrganisationChangeRequest
        {
            AdditionalYouTubeChannels = request.AdditionalYouTubeChannels?
                .Select(x => new Models.AdditionalYouTubeChannelChange(x?.YouTubeChannelId, x?.YouTubePlaylistId))
                .ToArray(),
            AdditionalYouTubeChannelIds = request.AdditionalYouTubeChannelIds?.ToArray()
        }));

    public static Models.NewsShowCreateCommand ToModel(this NewsShowCreateRequest request) => new()
    {
        Name = request.Name,
        NewsOrganisationId = request.NewsOrganisationId,
        Description = request.Description,
        Publisher = request.Publisher,
        Language = request.Language,
        SearchTerms = request.SearchTerms
    };

    public static Models.NewsShowChangeRequest ToModel(this NewsShowChangeRequest request) =>
        request.CopyServiceIdsTo(request.CopyPublisherFieldsTo(new Models.NewsShowChangeRequest
        {
            AdditionalYouTubeChannels = request.AdditionalYouTubeChannels?
                .Select(x => new Models.AdditionalYouTubeChannelChange(x?.YouTubeChannelId, x?.YouTubePlaylistId))
                .ToArray(),
            AdditionalYouTubeChannelIds = request.AdditionalYouTubeChannelIds?.ToArray()
        }));

    public static Models.NewsReportChangeRequest ToModel(this NewsReportChangeRequest request) =>
        request.CopyPlayableFieldsTo(new Models.NewsReportChangeRequest());

    private static T CopyPublisherFieldsTo<T>(this PublisherFieldsChangeRequest request, T model)
        where T : Models.PublisherFieldsChange
    {
        model.PublisherName = request.Publisher;
        model.Description = request.Description;
        model.Removed = request.Removed;
        model.IndexRemoved = request.IndexRemoved;
        model.Language = request.Language;
        model.TwitterHandle = request.TwitterHandle;
        model.BlueskyHandle = request.BlueskyHandle;
        model.HashTag = request.HashTag;
        model.EnrichmentHashTags = request.EnrichmentHashTags;
        model.SearchTerms = request.SearchTerms;
        model.KnownTerms = request.KnownTerms;
        model.DefaultSubject = request.DefaultSubject;
        model.IgnoredSubjects = request.IgnoredSubjects;
        model.IgnoredAssociatedSubjects = request.IgnoredAssociatedSubjects;
        return model;
    }

    private static T CopyServiceIdsTo<T>(this ServiceIdsChangeRequest request, T model)
        where T : Models.ServiceIdsChange
    {
        model.YouTubeChannelId = request.YouTubeChannelId;
        model.YouTubePlaylistId = request.YouTubePlaylistId;
        model.ClearYouTubeIndexingHints = request.ClearYouTubeIndexingHints;
        model.SpotifyId = request.SpotifyId;
        model.AppleId = request.AppleId;
        model.NullAppleId = request.NullAppleId;
        model.IndexAllEpisodes = request.IndexAllEpisodes;
        model.TitleRegex = request.TitleRegex;
        model.DescriptionRegex = request.DescriptionRegex;
        model.EpisodeMatchRegex = request.EpisodeMatchRegex;
        model.EpisodeIncludeTitleRegex = request.EpisodeIncludeTitleRegex;
        model.IgnoreAllEpisodes = request.IgnoreAllEpisodes;
        model.BypassShortEpisodeChecking = request.BypassShortEpisodeChecking;
        model.AlwaysPromoteAsHero = request.AlwaysPromoteAsHero;
        model.MinimumDuration = request.MinimumDuration;
        model.ReleaseAuthority = request.ReleaseAuthority;
        model.UnsetReleaseAuthority = request.UnsetReleaseAuthority;
        model.YouTubePublicationDelay = request.YouTubePublicationDelay;
        model.SkipEnrichingFromYouTube = request.SkipEnrichingFromYouTube;
        return model;
    }

    private static T CopyPlayableFieldsTo<T>(this PlayableFieldsChangeRequest request, T model)
        where T : Models.PlayableFieldsChange
    {
        model.Title = request.Title;
        model.Description = request.Description;
        model.Release = request.Release;
        model.Duration = request.Duration;
        model.Posted = request.Posted;
        model.Tweeted = request.Tweeted;
        model.BlueskyPosted = request.BlueskyPosted;
        model.UnBluesky = request.UnBluesky;
        model.MarkUnTweeted = request.MarkUnTweeted;
        model.Explicit = request.Explicit;
        model.Ignored = request.Ignored;
        model.Removed = request.Removed;
        model.Subjects = request.Subjects;
        model.SearchTerms = request.SearchTerms;
        model.HashTag = request.HashTag;
        model.Language = request.Language;
        model.Guests = request.Guests;
        model.Services = request.Services;
        model.AdditionalYouTube = ToYouTubeAlternateChanges(request.AdditionalYouTube);
        model.ExpectedAdditionalYouTubeIds = request.ExpectedAdditionalYouTubeIds;
        model.PromoteYouTubeId = request.PromoteYouTubeId;
        return model;
    }

    private static Models.YouTubeAlternateChange[]? ToYouTubeAlternateChanges(
        YouTubeAlternateChangeRequest[]? items) =>
        items?.Select(item =>
            new Models.YouTubeAlternateChange(item.YouTubeId, item.Url, item.Title, item.ChannelName)).ToArray();

    public static Models.DiscoverySubmitRequest ToModel(this DiscoverySubmitRequest request) => new()
    {
        DiscoveryResultsDocumentIds = request.DiscoveryResultsDocumentIds,
        ResultIds = request.ResultIds,
        LanguageDecisions = request.LanguageDecisions,
        IdentityDecisions = request.IdentityDecisions,
        SelectedIdentityKeys = request.SelectedIdentityKeys,
        KindDecisions = request.KindDecisions,
        SelectedKindKeys = request.SelectedKindKeys,
        SubjectSuggestions = request.SubjectSuggestions?
            // A null entry stays null, so validation reports it instead of this mapping throwing.
            .Select(s => s is null
                ? null!
                : new Models.DiscoverySubjectSuggestionInput(s.ResultId, s.Subject, s.Reason, s.MatchedTerms))
            .ToArray(),
        SubmissionNote = request.SubmissionNote,
        SubmitterItems = request.SubmitterItems,
        IdempotencyKey = request.IdempotencyKey
    };

    public static Models.DiscoverySubmitOutcomeRequest ToModel(this DiscoverySubmitOutcomeRequest request) => new()
    {
        DiscoveryResultsDocumentIds = request.DiscoveryResultsDocumentIds,
        ResultIds = request.ResultIds
    };

    public static Models.DiscoveryScheduleUpdateRequest ToModel(this DiscoveryScheduleUpdateRequest request) => new()
    {
        RunTimes = request.RunTimes,
        TimeZoneId = request.TimeZoneId,
        Enabled = request.Enabled
    };

    public static Models.SupportedLanguageAddRequest ToModel(this SupportedLanguageAddRequest request) => new()
    {
        Name = request.Name
    };

    public static Models.TitleCasingRulesAddLowerCaseTermRequest ToModel(
        this TitleCasingRulesAddLowerCaseTermRequest request) => new()
    {
        Term = request.Term
    };

    public static Models.TitleCasingRulesAddIgnoredSubjectRequest ToModel(
        this TitleCasingRulesAddIgnoredSubjectRequest request) => new()
    {
        Term = request.Term
    };

    public static Models.PushSubscription ToModel(this PushSubscription request) => new()
    {
        Endpoint = request.Endpoint,
        ExpirationTime = request.ExpirationTime,
        Keys = request.Keys.ToModel()
    };

    public static Models.PushSubscriptionKeys ToModel(this PushSubscriptionKeys keys) => new()
    {
        Auth = keys.Auth,
        P256dh = keys.P256dh
    };

    public static Models.SubmitUrlRequest ToModel(this SubmitUrlRequest request) => new()
    {
        Url = request.Url,
        PodcastId = request.PodcastId,
        PodcastName = request.PodcastName,
        ParentKind = request.ParentKind,
        ParentId = request.ParentId,
        ParentName = request.ParentName,
        PrefetchedMeta = request.PrefetchedMeta,
        LanguageDecision = request.LanguageDecision,
        IdentityDecision = request.IdentityDecision,
        SelectedIdentityKey = request.SelectedIdentityKey,
        ServiceLinkConflictDecision = request.ServiceLinkConflictDecision,
        ServiceLinkConflictEpisodeId = request.ServiceLinkConflictEpisodeId
    };

    public static Models.SubmitUrlPrepareRequest ToModel(this SubmitUrlPrepareRequest request) => new()
    {
        Url = request.Url
    };

    public static Models.SubmitUrlExtractRequest ToModel(this SubmitUrlExtractRequest request) => new()
    {
        Url = request.Url,
        Html = request.Html
    };
}
