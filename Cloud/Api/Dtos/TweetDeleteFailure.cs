using Api.Contracts;

namespace Api.Dtos;

/// <summary>Why an un-tweet could not delete the X post, so the curator knows what to do instead.</summary>
[ExportContract]
public enum TweetDeleteFailure
{
    /// <summary>X refused the delete for quota or usage-cap reasons (429, or 402 credits gone).</summary>
    TooManyRequests,

    /// <summary>Any other failure (X error, timeout, no post found by timeline search).</summary>
    Failed
}
