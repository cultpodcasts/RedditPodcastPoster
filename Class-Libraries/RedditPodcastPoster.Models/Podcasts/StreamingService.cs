using System.Text.Json.Serialization;

namespace RedditPodcastPoster.Models.Podcasts;

/// <summary>
/// Canonical streaming catalogue destinations (not Spotify/Apple/YouTube).
/// Declaration order is search-encode / image-coalesce order.
/// Submit contract <c>streamingServiceKeys</c> = <see cref="StreamingServiceWire.SubmitEligibleKeys"/>
/// (AllKeys minus <see cref="StreamingServiceSubmitRetiredAttribute"/> and
/// <see cref="StreamingServiceLinkOnlyAttribute"/>).
/// Wire keys are <see cref="JsonPropertyNameAttribute"/> values (Cosmos / search / submit).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StreamingService
{
    [JsonPropertyName("bbcSounds")]
    [StreamingServiceInfo("BBC Sounds", "bbc-sounds", false, "bbc.co.uk", "bbc.com")]
    BbcSounds,

    [JsonPropertyName("bbcIplayer")]
    [StreamingServiceInfo("BBC iPlayer", "bbc-iplayer", true, "bbc.co.uk", "bbc.com")]
    BbcIplayer,

    [JsonPropertyName("internetArchive")]
    [StreamingServiceInfo("Internet Archive", "internet-archive", true, "archive.org")]
    InternetArchive,

    [JsonPropertyName("vimeo")]
    [StreamingServiceInfo("Vimeo", "vimeo", true, "vimeo.com")]
    Vimeo,

    [JsonPropertyName("netflix")]
    [StreamingServiceInfo("Netflix", "netflix", true, "netflix.com")]
    Netflix,

    [JsonPropertyName("amazonPrime")]
    [StreamingServiceInfo("Amazon Prime Video", "amazon-prime", true, "primevideo.com", "amazon.com", "amazon.co.uk")]
    AmazonPrime,

    [JsonPropertyName("paramountPlus")]
    [StreamingServiceInfo("Paramount+", "paramount-plus", true, "paramountplus.com")]
    ParamountPlus,

    [JsonPropertyName("hboMax")]
    [StreamingServiceInfo("HBO Max", "hbo-max", true, "max.com", "hbomax.com")]
    HboMax,

    [JsonPropertyName("playSuisse")]
    [StreamingServiceInfo("Play Suisse", "play-suisse", true, "playsuisse.ch")]
    PlaySuisse,

    [JsonPropertyName("playRts")]
    [StreamingServiceInfo("Play RTS", "play-rts", true, "rts.ch")]
    PlayRts,

    [JsonPropertyName("tvnzPlus")]
    [StreamingServiceInfo("TVNZ+", "tvnz-plus", true, "tvnz.co.nz")]
    TvnzPlus,

    [JsonPropertyName("itvx")]
    [StreamingServiceInfo("ITVX", "itvx", true, "itv.com")]
    Itvx,

    [JsonPropertyName("channel4")]
    [StreamingServiceInfo("Channel 4", "channel4", true, "channel4.com", "all4.com")]
    Channel4,

    [JsonPropertyName("fawesome")]
    [StreamingServiceInfo("Fawesome", "fawesome", true, "fawesome.tv")]
    Fawesome,

    [JsonPropertyName("disneyPlus")]
    [StreamingServiceInfo("Disney+", "disney-plus", true, "disneyplus.com")]
    DisneyPlus,

    [JsonPropertyName("bitchute")]
    [StreamingServiceInfo("BitChute", "bitchute", true, "bitchute.com")]
    BcVideo,

    [JsonPropertyName("tubi")]
    [StreamingServiceInfo("Tubi", "tubi", true, "tubitv.com")]
    Tubi,

    [JsonPropertyName("discoveryPlus")]
    [StreamingServiceInfo("discovery+", "discovery-plus", true, "discoveryplus.com")]
    DiscoveryPlus,

    [JsonPropertyName("franceTv")]
    [StreamingServiceInfo("France TV", "france-tv", true, "france.tv")]
    FranceTv,

    [JsonPropertyName("arte")]
    [StreamingServiceInfo("ARTE", "arte", true, "arte.tv")]
    Arte,

    [JsonPropertyName("hulu")]
    [StreamingServiceInfo("Hulu", "hulu", true, "hulu.com")]
    [StreamingServiceSubmitRetired(
        "No usable episode catalogue pages; /watch/{id} redirects to series hub; public SEO episode pages do not exist.")]
    Hulu,

    [JsonPropertyName("peacock")]
    [StreamingServiceInfo("Peacock", "peacock", true, "peacocktv.com")]
    Peacock,

    [JsonPropertyName("appleTvPlus")]
    [StreamingServiceInfo("Apple TV+", "apple-tv-plus", true, "tv.apple.com")]
    AppleTvPlus,

    [JsonPropertyName("zdf")]
    [StreamingServiceInfo("ZDF", "zdf", true, "zdf.de")]
    Zdf,

    [JsonPropertyName("ard")]
    [StreamingServiceInfo("ARD", "ard", true, "ardmediathek.de")]
    Ard,

    [JsonPropertyName("canalPlus")]
    [StreamingServiceInfo("Canal+", "canal-plus", true, "canalplus.com")]
    CanalPlus,

    [JsonPropertyName("abcIview")]
    [StreamingServiceInfo("ABC iview", "abc-iview", true, "iview.abc.net.au")]
    AbcIview,

    [JsonPropertyName("cbcGem")]
    [StreamingServiceInfo("CBC Gem", "cbc-gem", true, "gem.cbc.ca")]
    CbcGem,

    [JsonPropertyName("abcListen")]
    [StreamingServiceInfo("ABC listen", "abc-listen", true, "abc.net.au")]
    AbcListen,

    [JsonPropertyName("kanopy")]
    [StreamingServiceInfo("Kanopy", "kanopy", true, "kanopy.com")]
    [StreamingServiceLinkOnly("Library-card streaming: links are stored and shown, with no page scraper yet.")]
    Kanopy
}
