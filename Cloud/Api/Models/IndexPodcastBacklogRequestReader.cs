using System.Text;
using System.Text.Json;
using Api.Dtos;

namespace Api.Models;

/// <summary>
/// Reads the optional JSON body of <c>POST podcast/index/{name}/backlog</c> (#1656) without the Isolated worker's
/// <c>[FromBody]</c> input conversion. That conversion throws when <c>Content-Type</c> is absent and on an empty body,
/// and the failure surfaces as HTTP 400 before the controller (and so before authorisation) runs. Reading the stream
/// here, only inside the authorised callback, keeps 401-before-body-read and makes the body genuinely optional.
/// </summary>
/// <remarks>
/// Rules (the <c>Content-Type</c> header is never consulted):
/// <list type="bullet">
/// <item>An empty or whitespace-only body, JSON <c>null</c> and <c>{}</c> mean <see cref="IndexPodcastBacklogRequest.RequirePreview"/> is false.</item>
/// <item><c>{"requirePreview":true}</c> and <c>{"requirePreview":false}</c> set it (property name is case-insensitive; other properties are ignored).</item>
/// <item>Malformed JSON, a non-object value (array, string, number, boolean), and a <c>requirePreview</c> that is not a JSON boolean
/// (string, number, object, array, <b>or null</b>) are invalid. <c>{"requirePreview":null}</c> is rejected rather than read as false because
/// <c>requirePreview</c> is the safety switch that stops a confirm running the slow full catalogue walk, and a null is ambiguous.</item>
/// </list>
/// </remarks>
public static class IndexPodcastBacklogRequestReader
{
    private const string RequirePreviewPropertyName = "requirePreview";

    /// <summary>The outcome of reading the body: a valid request, or an invalid body (HTTP 400).</summary>
    public readonly record struct Result(bool IsValid, IndexPodcastBacklogRequest Request)
    {
        public static Result Valid(bool requirePreview) =>
            new(true, new IndexPodcastBacklogRequest { RequirePreview = requirePreview });

        public static Result Invalid { get; } = new(false, new IndexPodcastBacklogRequest());
    }

    public static async Task<Result> ReadAsync(Stream? body, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return Result.Valid(false);
        }

        string text;
        using (var reader = new StreamReader(body, Encoding.UTF8, true, 1024, true))
        {
            text = await reader.ReadToEndAsync(cancellationToken);
        }

        return Parse(text);
    }

    public static Result Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Result.Valid(false);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return Result.Invalid;
        }

        using (document)
        {
            var root = document.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Null:
                    return Result.Valid(false);
                case JsonValueKind.Object:
                    break;
                default:
                    return Result.Invalid;
            }

            var requirePreview = false;
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, RequirePreviewPropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.True:
                        requirePreview = true;
                        break;
                    case JsonValueKind.False:
                        requirePreview = false;
                        break;
                    default:
                        return Result.Invalid;
                }
            }

            return Result.Valid(requirePreview);
        }
    }
}
