using System.Text.Json;

namespace RemovedContentReport.Availability;

public enum OEmbedOutcome
{
    /// <summary>200.</summary>
    Available,

    /// <summary>404.</summary>
    Unavailable,

    /// <summary>401 or 403: private, or only not shown on other sites. Never on its own a dead video.</summary>
    Refused
}

/// <summary>The answers already had, so that a later run does not ask again.</summary>
public interface IAvailabilityResultsStore
{
    IReadOnlyDictionary<string, OEmbedOutcome> Load(string path);

    void Append(string path, string videoId, OEmbedOutcome outcome);
}

/// <summary>One JSON line per video, written as each answer arrives, so a stopped run loses nothing.</summary>
public sealed class FileAvailabilityResultsStore : IAvailabilityResultsStore
{
    private sealed record Line(string VideoId, string Outcome);

    public IReadOnlyDictionary<string, OEmbedOutcome> Load(string path)
    {
        var results = new Dictionary<string, OEmbedOutcome>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return results;
        }

        foreach (var text in File.ReadLines(path).Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var line = JsonSerializer.Deserialize<Line>(text)!;
            results[line.VideoId] = Enum.Parse<OEmbedOutcome>(line.Outcome);
        }

        return results;
    }

    public void Append(string path, string videoId, OEmbedOutcome outcome) =>
        File.AppendAllText(path,
            JsonSerializer.Serialize(new Line(videoId, outcome.ToString())) + Environment.NewLine);
}
