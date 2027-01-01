using System.Text.Json;
using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;

namespace RedditPodcastPoster.Models.Podcasts;

/// <summary>
/// Carries a value declared as <see cref="PodcastBase"/> through JSON as its concrete kind (#2323), for example the
/// <c>PodcastEpisode</c> pairs passed between Durable activities. The kind is read from the <c>type</c> member every
/// podcast already writes, so JSON written while the declared type was <see cref="Podcast"/> still reads. Anything
/// not marked <see cref="ModelType.NewsPodcast"/> is a <see cref="Podcast"/>.
/// </summary>
public sealed class PodcastBaseJsonConverter : JsonConverter<PodcastBase>
{
    private const string KindProperty = "type";

    public override PodcastBase Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var element = document.RootElement;
        return IsNewsPodcast(element)
            ? element.Deserialize<NewsPodcast>(options)!
            : element.Deserialize<Podcast>(options)!;
    }

    public override void Write(Utf8JsonWriter writer, PodcastBase value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, value.GetType(), options);

    private static bool IsNewsPodcast(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(KindProperty, out var kind) &&
        kind.ValueKind == JsonValueKind.String &&
        string.Equals(kind.GetString(), nameof(ModelType.NewsPodcast), StringComparison.OrdinalIgnoreCase);
}
