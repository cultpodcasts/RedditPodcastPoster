using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

[ExportContract]
public class EpisodeUpdateResponse
{
    [JsonPropertyName("tweetDeleted")]
    public bool? TweetDeleted { get; set; }

    /// <summary>
    /// Set only when <c>tweetDeleted</c> is false: why X did not delete the post. <c>TooManyRequests</c> (quota) means
    /// the curator can delete it by hand, then send <c>markUnTweeted: true</c>.
    /// </summary>
    [JsonPropertyName("tweetDeleteFailure")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TweetDeleteFailure? TweetDeleteFailure { get; set; }

    /// <summary>
    /// Set only when <c>tweetDeleted</c> is false and the item has a stored X post id (older items have only the
    /// legacy tweeted flag): the id of the live post, for <c>https://x.com/i/web/status/{id}</c>.
    /// </summary>
    [JsonPropertyName("tweetPostId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TweetPostId { get; set; }

    [JsonPropertyName("blueskyPostDeleted")]
    public bool? BlueskyPostDeleted { get; set; }

    /// <summary>True when the edit changed nothing; omitted otherwise.</summary>
    [JsonPropertyName("noChange")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? NoChange { get; set; }

    [JsonPropertyName("searchIndexerState")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SearchIndexerState? SearchIndexerState { get; set; }
}