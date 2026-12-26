using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Models;

/// <summary>
/// The <c>X-Submit-Staging</c> request header (#1813): exactly <c>1</c> asks <c>POST api/SubmitUrl</c> to stage the submit
/// (when <c>submitStaging:Enabled</c>). Any other value, or no header, leaves the submit as it was. The body can never ask
/// for staging.
/// </summary>
public static class SubmitStagingHeader
{
    public const string Name = "X-Submit-Staging";

    public static bool IsRequested(HttpRequestData request) =>
        request.Headers.TryGetValues(Name, out var values)
        && values.Any(value => string.Equals(value?.Trim(), "1", StringComparison.Ordinal));
}
