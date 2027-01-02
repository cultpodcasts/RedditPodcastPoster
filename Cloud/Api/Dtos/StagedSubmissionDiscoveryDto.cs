using System.Text.Json.Serialization;
using Api.Contracts;
using RedditPodcastPoster.Models.Serialization;

namespace Api.Dtos;

/// <summary>
/// What the Discovery card showed for a staged Discovery item (#2333), read from its Discovery result when the item is
/// read. Nothing is stored on the item.
/// </summary>
[ExportContract]
public sealed class StagedSubmissionDiscoveryDto
{
    [JsonPropertyName("image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Image { get; init; }

    [JsonPropertyName("showName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowName { get; init; }

    [JsonPropertyName("showDescription")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowDescription { get; init; }

    [JsonPropertyName("episodeName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeName { get; init; }

    [JsonPropertyName("episodeDescription")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeDescription { get; init; }

    [JsonPropertyName("released")]
    public required DateTime Released { get; init; }

    [JsonPropertyName("duration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? Duration { get; init; }

    /// <summary>Service key (<c>spotify</c>, <c>apple</c>, <c>youtube</c>) to link.</summary>
    [JsonPropertyName("services")]
    public required Dictionary<string, string> Services { get; init; }

    [JsonPropertyName("youTubeViews")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? YouTubeViews { get; init; }

    [JsonPropertyName("youTubeChannelMembers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? YouTubeChannelMembers { get; init; }

    [JsonPropertyName("containsSyntheticMedia")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ContainsSyntheticMedia { get; init; }

    [JsonPropertyName("guests")]
    public required string[] Guests { get; init; }

    [JsonPropertyName("acceptProbability")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? AcceptProbability { get; init; }

    [JsonPropertyName("subjects")]
    public required string[] Subjects { get; init; }

    /// <summary>Why each subject matched. Omitted on a result from before this was recorded.</summary>
    [JsonPropertyName("subjectMatches")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionDiscoverySubjectMatchDto[]? SubjectMatches { get; init; }

    /// <summary>The parents the card showed as matching.</summary>
    [JsonPropertyName("matchingPodcasts")]
    public required StagedSubmissionDiscoveryPodcastDto[] MatchingPodcasts { get; init; }

    public static StagedSubmissionDiscoveryDto From(DiscoveryResponse.Item card) => new()
    {
        Image = card.ImageUrl?.ToString(),
        ShowName = card.ShowName,
        ShowDescription = card.ShowDescription,
        EpisodeName = card.EpisodeName,
        EpisodeDescription = card.Description,
        Released = UtcDateTimes.ToUtc(card.Released),
        Duration = card.Length,
        Services = new (string Key, Uri? Url)[]
            {
                ("spotify", card.Urls.Spotify), ("apple", card.Urls.Apple), ("youtube", card.Urls.YouTube)
            }
            .Where(x => x.Url != null)
            .ToDictionary(x => x.Key, x => x.Url!.ToString()),
        YouTubeViews = card.YouTubeViews,
        YouTubeChannelMembers = card.YouTubeChannelMembers,
        ContainsSyntheticMedia = card.ContainsSyntheticMedia,
        Guests = card.Guests?.ToArray() ?? [],
        AcceptProbability = card.AcceptProbability,
        Subjects = card.Subjects?.ToArray() ?? [],
        SubjectMatches = card.SubjectMatches?
            .Select(x => new StagedSubmissionDiscoverySubjectMatchDto
            {
                Subject = x.Subject, Term = x.Term, Source = x.Source.ToString()
            })
            .ToArray(),
        MatchingPodcasts = (card.MatchingPodcasts ?? [])
            .Select(x => new StagedSubmissionDiscoveryPodcastDto
            {
                Id = x.Id,
                Name = x.Name,
                Removed = !x.IsVisible,
                VisibleEpisodes = x.VisibleEpisodes,
                Kind = x.Kind,
                Language = x.Language
            })
            .ToArray()
    };
}

[ExportContract]
public sealed class StagedSubmissionDiscoverySubjectMatchDto
{
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("term")]
    public required string Term { get; init; }

    /// <summary><c>Title</c>, <c>Description</c> or <c>PodcastDefault</c>.</summary>
    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

[ExportContract]
public sealed class StagedSubmissionDiscoveryPodcastDto
{
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("removed")]
    public required bool Removed { get; init; }

    [JsonPropertyName("visibleEpisodes")]
    public required int VisibleEpisodes { get; init; }

    [JsonPropertyName("kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }
}
