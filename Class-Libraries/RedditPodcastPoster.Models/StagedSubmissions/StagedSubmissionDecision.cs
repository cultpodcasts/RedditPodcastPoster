using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.ContentKinds;

namespace RedditPodcastPoster.Models.StagedSubmissions;

/// <summary>
/// The curator's decisions for one staged item (#1211 / S7, proposal §3.5): the kind, the parent (an existing one by
/// id, or a new one by name), the language and identity answers, and the child's edits. A SupervisedCurator's Add
/// stores it on the document; a non-supervised commit passes one directly. The gate answers are plain strings
/// (<c>add</c>, <c>continue</c>, <c>cancel</c>, <c>select</c>) so this model does not depend on UrlSubmission.
/// </summary>
public sealed class StagedSubmissionDecision
{
    [JsonPropertyName("kind")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(10)]
    public ContentKind Kind { get; set; }

    /// <summary>Parent kind. <c>null</c> for a film.</summary>
    [JsonPropertyName("parentKind")]
    [JsonPropertyOrder(20)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StagedSubmissionParentKind? ParentKind { get; set; }

    /// <summary>The existing parent's id. <c>null</c> when a new parent is created (or for a film).</summary>
    [JsonPropertyName("parentId")]
    [JsonPropertyOrder(30)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParentId { get; set; }

    /// <summary>Name for a new parent. Used only when <see cref="ParentId"/> is <c>null</c>.</summary>
    [JsonPropertyName("newParentName")]
    [JsonPropertyOrder(40)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewParentName { get; set; }

    /// <summary>Language gate answer: <c>add</c>, <c>continue</c> or <c>cancel</c>. Required when the scrape holds a language.</summary>
    [JsonPropertyName("language")]
    [JsonPropertyOrder(50)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; set; }

    /// <summary>Identity gate answer: <c>select</c>, <c>continue</c> or <c>cancel</c>. Required when the scrape holds candidates.</summary>
    [JsonPropertyName("identity")]
    [JsonPropertyOrder(60)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Identity { get; set; }

    /// <summary>The identity candidate key chosen with <c>select</c>.</summary>
    [JsonPropertyName("selectedIdentityKey")]
    [JsonPropertyOrder(70)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectedIdentityKey { get; set; }

    /// <summary>The curator's edit to the child's title. <c>null</c> keeps the scraped title.</summary>
    [JsonPropertyName("title")]
    [JsonPropertyOrder(80)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }

    /// <summary>The curator's edit to the child's description. <c>null</c> keeps the scraped description.</summary>
    [JsonPropertyName("description")]
    [JsonPropertyOrder(90)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}
