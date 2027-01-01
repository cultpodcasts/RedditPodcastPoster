using System.Text;
using System.Text.Json;

namespace Api.Models;

/// <summary>
/// Reads the optional JSON body of <c>POST StagedSubmissions/{id}/discard</c> (#2332) from the stream rather than through
/// <c>[FromBody]</c>, whose conversion answers 400 for an empty body or a missing <c>Content-Type</c>. Same approach as
/// <see cref="IndexPodcastBacklogRequestReader"/>.
/// </summary>
/// <remarks>
/// An empty or whitespace body, JSON <c>null</c>, <c>{}</c> and a null <c>reason</c> all mean no reason. Malformed JSON,
/// a non-object value and a <c>reason</c> that is not a string are invalid (HTTP 400).
/// </remarks>
public static class StagedSubmissionDiscardRequestReader
{
    private const string ReasonPropertyName = "reason";

    public readonly record struct Result(bool IsValid, string? Reason);

    public static async Task<Result> ReadAsync(Stream? body, CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return new Result(true, null);
        }

        string text;
        using (var reader = new StreamReader(body, Encoding.UTF8, true, 1024, true))
        {
            text = await reader.ReadToEndAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new Result(true, null);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Null)
            {
                return new Result(true, null);
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Result(false, null);
            }

            string? reason = null;
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, ReasonPropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                {
                    return new Result(false, null);
                }

                reason = property.Value.GetString();
            }

            return new Result(true, reason);
        }
        catch (JsonException)
        {
            return new Result(false, null);
        }
    }
}
