namespace Api.Models;

public class NewsShowChangeRequest : ServiceIdsChange
{
    /// <summary>
    /// Null = unchanged; a list (possibly empty) replaces the show's <c>additionalYouTubeChannels</c> (#1616).
    /// Each entry is a channel id and an optional playlist id on that channel.
    /// </summary>
    public AdditionalYouTubeChannelChange[]? AdditionalYouTubeChannels { get; set; }

    /// <summary>
    /// Older channel-id-only form of <see cref="AdditionalYouTubeChannels"/>. Null = unchanged. Sending both forms is refused (400).
    /// </summary>
    public string[]? AdditionalYouTubeChannelIds { get; set; }
}
