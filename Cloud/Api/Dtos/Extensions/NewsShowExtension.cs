using Api.Models;
using RedditPodcastPoster.Models.News;

namespace Api.Dtos.Extensions;

public static class NewsShowExtension
{
    public static NewsShowDto ToDto(this NewsShow show)
    {
        var dto = new NewsShowDto
        {
            NewsOrganisationId = show.NewsOrganisationId,
            NewsOrganisationName = show.NewsOrganisationName
        }.WithPublisherFields(show).WithServiceIds(show.Indexing);

        var channels = show.AdditionalYouTubeChannels ?? [];
        dto.AdditionalYouTubeChannels = channels
            .Select(x => new AdditionalYouTubeChannelDto
            {
                YouTubeChannelId = x.YouTubeChannelId,
                YouTubePlaylistId = x.YouTubePlaylistId
            })
            .ToArray();
        dto.AdditionalYouTubeChannelIds = channels.Select(x => x.YouTubeChannelId).ToArray();
        return dto;
    }

    public static NewsShowCreateResponse ToDto(this NewsShowCreateResult result) => new()
    {
        Id = result.Id,
        Name = result.Name,
        NewsOrganisationId = result.NewsOrganisationId,
        NewsOrganisationName = result.NewsOrganisationName,
        Message = result.Error
    };
}
