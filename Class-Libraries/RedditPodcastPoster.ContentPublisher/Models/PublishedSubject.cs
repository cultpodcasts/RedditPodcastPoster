using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Subjects;

namespace RedditPodcastPoster.ContentPublisher.Models;

/// <summary>
/// One entry of the R2 <c>subjects</c> object. Everything except <c>name</c> is omitted when the subject has none.
/// </summary>
public sealed record PublishedSubject(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("aliases")] string[]? Aliases,
    [property: JsonPropertyName("associatedSubjects")] string[]? AssociatedSubjects,
    [property: JsonPropertyName("isMetaSubject")] bool? IsMetaSubject)
{
    public static PublishedSubject From(Subject subject) =>
        new(
            subject.Name,
            NullIfEmpty(subject.Aliases),
            NullIfEmpty(subject.AssociatedSubjects),
            subject.SubjectType == SubjectType.Meta ? true : null);

    private static string[]? NullIfEmpty(string[]? values) => values is { Length: > 0 } ? values : null;
}
