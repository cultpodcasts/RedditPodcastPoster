using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.UrlSubmission.Languages;

/// <summary>
/// The one source of the supported-language list a submit hands to the language gate (#1701): the stored
/// <see cref="SupportedLanguagesConfig"/> singleton, or its default when none is stored. The immediate Submit URL, the
/// discovery curation submit and the staged commit writer all read it here, so a staged commit and an immediate submit
/// of the same episode admit the same languages.
/// </summary>
public static class SupportedLanguageCodeSource
{
    public static async Task<IReadOnlyCollection<string>> Load(ILookupRepository lookupRepository)
    {
        ArgumentNullException.ThrowIfNull(lookupRepository);
        var pending = lookupRepository.GetSupportedLanguagesConfig();
        var config = pending == null ? null : await pending;
        config ??= SupportedLanguagesConfig.CreateDefault();
        return config.Languages.Select(x => x.Code).ToArray();
    }
}
