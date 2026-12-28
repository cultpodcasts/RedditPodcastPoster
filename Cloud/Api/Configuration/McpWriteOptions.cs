namespace Api.Configuration;

/// <summary>Settings for the writes an agent may make through the api Worker (#2200), section <c>mcpWrite</c>.</summary>
public class McpWriteOptions
{
    /// <summary>The value the Worker sends in <c>x-mcp-write-proof</c>. Unset, empty or <c>off</c> refuses every agent write.</summary>
    public string? Proof { get; set; }
}
