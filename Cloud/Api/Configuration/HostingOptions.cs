namespace Api.Configuration;

public class HostingOptions
{
    public string[] UserRoles { get; set; } = [];
    public bool TestMode { get; set; }

    /// <summary>
    /// Off by default. Turn on only when App Service Authentication is enabled on the host: the caller is then read
    /// from the <c>X-MS-CLIENT-PRINCIPAL</c> header it supplies. When off, that header is ignored.
    /// </summary>
    public bool UseAppServiceAuthentication { get; set; }
}