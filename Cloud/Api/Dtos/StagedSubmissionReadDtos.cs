using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Models.StagedSubmissions;

namespace Api.Dtos;

/// <summary>
/// Best-guess kind for a staged item (#1845). <c>alternatives</c> stay server-side. <c>reasons</c> is omitted when empty.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionGuessDto
{
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("confidence")]
    public required string Confidence { get; init; }

    [JsonPropertyName("reasons")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Reasons { get; init; }

    public static StagedSubmissionGuessDto From(StagedSubmissionGuess guess) => new()
    {
        Kind = guess.Kind.ToString(),
        Confidence = guess.Confidence.ToString(),
        Reasons = guess.Reasons is { Length: > 0 } ? guess.Reasons : null
    };
}

/// <summary>Server-derived owner of a platform link (#1845). Unset ids are omitted.</summary>
[ExportContract]
public sealed class StagedSubmissionOwnerDto
{
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonPropertyName("spotifyShowId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpotifyShowId { get; init; }

    [JsonPropertyName("applePodcastId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ApplePodcastId { get; init; }

    [JsonPropertyName("youTubeChannelId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubeChannelId { get; init; }

    public static StagedSubmissionOwnerDto From(StagedSubmissionOwner owner) => new()
    {
        Title = owner.Title,
        SpotifyShowId = owner.SpotifyShowId,
        ApplePodcastId = owner.ApplePodcastId,
        YouTubeChannelId = owner.YouTubeChannelId
    };
}

/// <summary>Draft for a new parent (#1845).</summary>
[ExportContract]
public sealed class StagedSubmissionParentDraftDto
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("publisher")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Publisher { get; init; }

    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }
}

/// <summary>Proposed parent of a staged item (#1845): existing (<c>id</c>), new (<c>draft</c>) or ambiguous (<c>candidateIds</c>).</summary>
[ExportContract]
public sealed class StagedSubmissionProposedParentDto
{
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("draft")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionParentDraftDto? Draft { get; init; }

    [JsonPropertyName("candidateIds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? CandidateIds { get; init; }

    public static StagedSubmissionProposedParentDto From(StagedSubmissionParent parent) => new()
    {
        Mode = parent.Mode.ToString(),
        Kind = parent.Kind.ToString(),
        Id = parent.Id,
        Name = parent.Name,
        Draft = parent.Draft is null
            ? null
            : new StagedSubmissionParentDraftDto
            {
                Name = parent.Draft.Name,
                Publisher = parent.Draft.Publisher,
                Language = parent.Draft.Language
            },
        CandidateIds = parent.CandidateIds
    };
}

[ExportContract]
public sealed class StagedSubmissionLanguageSignalDto
{
    [JsonPropertyName("field")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Field { get; init; }

    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    [JsonPropertyName("excerpt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Excerpt { get; init; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionLanguageHoldDto
{
    [JsonPropertyName("code")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("signals")]
    public required StagedSubmissionLanguageSignalDto[] Signals { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionLanguageDto
{
    /// <summary>Detected language code; omitted = English (as on episodes).</summary>
    [JsonPropertyName("detected")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Detected { get; init; }

    /// <summary>Omitted when no language decision is required.</summary>
    [JsonPropertyName("hold")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionLanguageHoldDto? Hold { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionIdentityCandidateDto
{
    [JsonPropertyName("key")]
    public required string Key { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("year")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Year { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    [JsonPropertyName("tmdbId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbId { get; init; }

    [JsonPropertyName("tvdbId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TvdbId { get; init; }

    [JsonPropertyName("pageUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? PageUrl { get; init; }

    [JsonPropertyName("thumbnailUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? ThumbnailUrl { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionIdentityDto
{
    [JsonPropertyName("target")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }

    [JsonPropertyName("query")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query { get; init; }

    [JsonPropertyName("candidates")]
    public required StagedSubmissionIdentityCandidateDto[] Candidates { get; init; }
}

/// <summary>
/// The stored scrape summary a curator needs (#1845): the header, the kind forms and the language and identity prompts.
/// It is the stored summary, not a raw scrape payload. Unset fields are omitted; <c>services</c> is always an object.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionScrapedDto
{
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    [JsonPropertyName("showName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowName { get; init; }

    [JsonPropertyName("publisher")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Publisher { get; init; }

    /// <summary>UTC ISO-8601 <c>Z</c>; a date-only release is midnight UTC.</summary>
    [JsonPropertyName("release")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? Release { get; init; }

    [JsonPropertyName("duration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? Duration { get; init; }

    [JsonPropertyName("explicit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Explicit { get; init; }

    [JsonPropertyName("madeAsFilm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MadeAsFilm { get; init; }

    [JsonPropertyName("image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? Image { get; init; }

    /// <summary>Service key to URL.</summary>
    [JsonPropertyName("services")]
    public required Dictionary<string, Uri> Services { get; init; }

    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionLanguageDto? Language { get; init; }

    [JsonPropertyName("identity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionIdentityDto? Identity { get; init; }

    /// <summary>Maps the stored scrape. <paramref name="includeDescription"/> is false on list items (the full text is several KB each).</summary>
    public static StagedSubmissionScrapedDto From(StagedSubmissionScrapedItem? scraped, bool includeDescription = true)
    {
        scraped ??= new StagedSubmissionScrapedItem();
        return new StagedSubmissionScrapedDto
    {
        Title = scraped.Title,
        Description = includeDescription ? scraped.Description : null,
        ShowName = scraped.ShowName,
        Publisher = scraped.Publisher,
        Release = scraped.Release is { } release ? UtcDateTimes.ToUtc(release) : null,
        Duration = scraped.Duration,
        Explicit = scraped.Explicit,
        MadeAsFilm = scraped.MadeAsFilm,
        Image = scraped.Image,
        Services = new Dictionary<string, Uri>(scraped.Services ?? new Dictionary<string, Uri>()),
        Language = scraped.Language is null
            ? null
            : new StagedSubmissionLanguageDto
            {
                Detected = scraped.Language.Detected,
                Hold = scraped.Language.Hold is null
                    ? null
                    : new StagedSubmissionLanguageHoldDto
                    {
                        Code = scraped.Language.Hold.Code,
                        Name = scraped.Language.Hold.Name,
                        Signals = (scraped.Language.Hold.Signals ?? [])
                            .Select(s => new StagedSubmissionLanguageSignalDto
                            {
                                Field = s.Field, Label = s.Label, Excerpt = s.Excerpt, Reason = s.Reason
                            })
                            .ToArray()
                    }
            },
        Identity = scraped.Identity is null
            ? null
            : new StagedSubmissionIdentityDto
            {
                Target = scraped.Identity.Target,
                Query = scraped.Identity.Query,
                Candidates = (scraped.Identity.Candidates ?? [])
                    .Select(c => new StagedSubmissionIdentityCandidateDto
                    {
                        Key = c.Key, Title = c.Title, Year = c.Year, Kind = c.Kind, Description = c.Description, Source = c.Source,
                        TmdbId = c.TmdbId, TvdbId = c.TvdbId, PageUrl = c.PageUrl, ThumbnailUrl = c.ThumbnailUrl
                    })
                    .ToArray()
            }
    };
    }
}
