namespace Api.Models;

/// <summary>Which attach route is being undone (RPP #1876).</summary>
public enum EpisodeAttachKind
{
    YouTubeAlternate,
    FilmTrailer,
    TvShowTrailer
}

/// <summary>What the episode was attached to. <c>TvShow</c> is only valid for a TV show trailer.</summary>
public enum EpisodeAttachTargetKind
{
    Episode,
    TvShowEpisode,
    Film,
    NewsReport,
    TvShow
}
