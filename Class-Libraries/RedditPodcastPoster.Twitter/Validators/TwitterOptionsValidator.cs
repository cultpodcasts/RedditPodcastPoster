using Microsoft.Extensions.Options;
using RedditPodcastPoster.Twitter.Configuration;

namespace RedditPodcastPoster.Twitter.Validators;

/// <summary>
/// Validates <see cref="TwitterOptions"/> for posting hosts (Indexer, Api, Poster).
/// Not registered by <c>AddXOAuth2TokenServices</c> — the exchange/authorize consoles report missing
/// credentials themselves.
/// </summary>
public class TwitterOptionsValidator : IValidateOptions<TwitterOptions>
{
    public ValidateOptionsResult Validate(string? name, TwitterOptions options)
    {
        var failures = new List<string>();

        if (options.RequestTimeoutSeconds <= 0)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.RequestTimeoutSeconds)} must be > 0 " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.RequestTimeoutSeconds)}).");
        }

        if (options.MaxPosts <= 0)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.MaxPosts)} must be > 0 " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.MaxPosts)}).");
        }
        else if (options.MaxPosts > TwitterOptions.MaxPostsLimit)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.MaxPosts)} must be <= {TwitterOptions.MaxPostsLimit} " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.MaxPosts)}).");
        }

        if (options.MaxFailures <= 0)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.MaxFailures)} must be > 0 " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.MaxFailures)}).");
        }
        else if (options.MaxFailures > TwitterOptions.MaxFailuresLimit)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.MaxFailures)} must be <= {TwitterOptions.MaxFailuresLimit} " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.MaxFailures)}).");
        }

        if (options.UrlPostCostDollars <= 0)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.UrlPostCostDollars)} must be > 0 " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.UrlPostCostDollars)}).");
        }

        if (options.DailyBudgetDollars < 0)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.DailyBudgetDollars)} must be >= 0 " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.DailyBudgetDollars)}).");
        }
        else if (options.DailyBudgetDollars > TwitterOptions.DailyBudgetDollarsLimit)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.DailyBudgetDollars)} must be <= {TwitterOptions.DailyBudgetDollarsLimit} " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.DailyBudgetDollars)}).");
        }

        // Each limit alone lets a mistyped price (0.02 for 0.20) multiply the posts a day, each billed at the real one.
        if (options.DailyBudgetDollars is >= 0 and <= TwitterOptions.DailyBudgetDollarsLimit &&
            options.UrlPostCostDollars > 0 &&
            options.DailyBudgetDollars / options.UrlPostCostDollars >= TwitterOptions.DailyUrlPostCapLimit + 1)
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.DailyBudgetDollars)} / " +
                $"{nameof(TwitterOptions.UrlPostCostDollars)} must allow at most {TwitterOptions.DailyUrlPostCapLimit} " +
                $"URL posts a day (config keys: {TwitterOptions.SectionName}__{nameof(TwitterOptions.DailyBudgetDollars)}, " +
                $"{TwitterOptions.SectionName}__{nameof(TwitterOptions.UrlPostCostDollars)}).");
        }

        if (options.ApiBaseAddress is not { IsAbsoluteUri: true })
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.ApiBaseAddress)} must be an absolute URI " +
                $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.ApiBaseAddress)}).");
        }

        switch (options.AuthMode)
        {
            case TwitterAuthMode.OAuth1:
                Require(failures, options.ConsumerKey, nameof(TwitterOptions.ConsumerKey));
                Require(failures, options.ConsumerSecret, nameof(TwitterOptions.ConsumerSecret));
                Require(failures, options.AccessToken, nameof(TwitterOptions.AccessToken));
                Require(failures, options.AccessTokenSecret, nameof(TwitterOptions.AccessTokenSecret));
                break;
            case TwitterAuthMode.OAuth2:
                Require(failures, options.OAuth2ClientId, nameof(TwitterOptions.OAuth2ClientId));
                Require(failures, options.OAuth2ClientSecret, nameof(TwitterOptions.OAuth2ClientSecret));
                break;
            default:
                failures.Add(
                    $"{nameof(TwitterOptions)}.{nameof(TwitterOptions.AuthMode)} must be " +
                    $"{nameof(TwitterAuthMode.OAuth1)} or {nameof(TwitterAuthMode.OAuth2)} " +
                    $"(config key: {TwitterOptions.SectionName}__{nameof(TwitterOptions.AuthMode)}).");
                break;
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Require(List<string> failures, string? value, string property)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add(
                $"{nameof(TwitterOptions)}.{property} must not be null or empty " +
                $"(config key: {TwitterOptions.SectionName}__{property}).");
        }
    }
}
