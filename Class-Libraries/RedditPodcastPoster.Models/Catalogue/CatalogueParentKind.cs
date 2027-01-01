using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>
/// Curator transfer / submit target of a catalogue parent. Film is not a parent and is not a member.
/// JSON names match the enum identifiers (<c>TvShow</c>, <c>NewsOrganisation</c>, <c>NewsShow</c>, <c>NewsPodcast</c>).
/// <c>NewsPodcast</c> (ADR 0008) is declared for the transfer write path; no submit, routing or transfer request
/// accepts it yet.
/// Integer JSON values are rejected (<c>allowIntegerValues: false</c>).
/// Note: a Podcast kind-transfer target is only <c>TvShow</c> or <c>NewsOrganisation</c>
/// (<c>PodcastKindTransferEnqueueService</c>); <c>NewsShow</c> is a submit/routing target and the
/// destination of report and TvShow→NewsShow moves (#1616), never a direct podcast transfer target
/// (a show always belongs to exactly one news organisation, which a podcast transfer does not supply).
/// </summary>
[JsonConverter(typeof(CatalogueParentKindJsonConverter))]
public enum CatalogueParentKind
{
    TvShow,
    NewsOrganisation,
    NewsShow,
    NewsPodcast
}

/// <summary>
/// String-name only converter for <see cref="CatalogueParentKind"/>.
/// </summary>
public sealed class CatalogueParentKindJsonConverter()
    : JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false);
