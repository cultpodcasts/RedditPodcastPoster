namespace RemovedContentReport;

/// <summary>The little a spot check reads about each series before choosing which to load.</summary>
public sealed class SpotCheckSeriesRef
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool? Removed { get; set; }
}
