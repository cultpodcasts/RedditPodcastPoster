namespace Api.Models;

public class EpisodePublishRequest
{
    public bool Post { get; set; }

    public bool Tweet { get; set; }

    public bool BlueskyPost { get; set; }

    /// <summary>Null (not answered) counts (#2321).</summary>
    public bool? CountsTowardsDailyLimit { get; set; }
}
