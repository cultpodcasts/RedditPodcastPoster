namespace Api.Services.Discovery;

/// <summary>Limits on a supervised submit from an MCP sign-in (#2241).</summary>
public static class DiscoveryMcpSubmitRules
{
    /// <summary>The most discovery reports one submit can carry.</summary>
    public const int MaxReports = 50;
}
