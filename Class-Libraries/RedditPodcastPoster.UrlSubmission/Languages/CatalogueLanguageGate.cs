using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Languages;

public sealed class CatalogueLanguageGate(
    ICatalogueLanguageDetector detector,
    ISupportedLanguageRegistrar registrar) : ICatalogueLanguageGate
{
    public async Task<CatalogueLanguageAdmission> Evaluate(
        CatalogueLanguageTexts texts,
        bool creatingNewParent,
        SubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.EnforceLanguageGate)
        {
            return CatalogueLanguageAdmission.Proceed();
        }

        if (options.LanguageChoice == CatalogueLanguageChoice.Cancel)
        {
            return CatalogueLanguageAdmission.NeedsPrompt(new CatalogueLanguageHold(string.Empty, string.Empty, []));
        }

        var detection = detector.Detect(texts);
        if (creatingNewParent && string.IsNullOrWhiteSpace(detection.Code))
        {
            // #1926: text detection has no winner; fall back to the language the source itself declares, for a new parent only (an existing parent keeps its own).
            detection = DeclaredLanguageDetection(texts.DeclaredLanguage) ?? detection;
        }

        if (string.IsNullOrWhiteSpace(detection.Code) || EpisodeLanguageResolution.IsEnglish(detection.Code))
        {
            return CatalogueLanguageAdmission.Proceed();
        }

        var code = detection.Code.Trim().ToLowerInvariant();
        var supported = new HashSet<string>(
            options.SupportedLanguageCodes ?? [],
            StringComparer.OrdinalIgnoreCase);
        var known = supported.Contains(code);

        if (!known && options.LanguageChoice == CatalogueLanguageChoice.Unset)
        {
            return CatalogueLanguageAdmission.NeedsPrompt(new CatalogueLanguageHold(
                code,
                detection.EnglishName ?? code,
                detection.Signals));
        }

        if (options.LanguageChoice == CatalogueLanguageChoice.Continue)
        {
            return CatalogueLanguageAdmission.Proceed();
        }

            if (!known && options.LanguageChoice == CatalogueLanguageChoice.Add)
        {
            var name = detection.EnglishName;
            if (string.IsNullOrWhiteSpace(name) ||
                !NeutralCultureLanguageLookup.TryResolveByEnglishName(name, out var resolved, out var canonical) ||
                !resolved.Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                if (!NeutralCultureLanguageLookup.TryResolveByCode(code, out canonical))
                {
                    throw new CatalogueLanguageRegistrationException(
                        $"Detected language '{code}' is not a neutral culture and cannot be added.");
                }
            }

            if (!options.LanguageProbe)
            {
                await registrar.RegisterAsync(canonical, cancellationToken);
            }

            known = true;
        }

        if (!known || !creatingNewParent)
        {
            return CatalogueLanguageAdmission.Proceed();
        }

        var stored = EpisodeLanguageResolution.ToStoredLanguage(code);
        return stored == null
            ? CatalogueLanguageAdmission.Proceed()
            : CatalogueLanguageAdmission.Proceed(stored, setsDefault: true);
    }

    /// <summary>
    /// A language the source declares (for example YouTube <c>nl</c> or <c>nl-NL</c>), reduced to its neutral code.
    /// Null for English, an empty or unrecognised tag (<c>und</c>, <c>zxx</c>, junk): nothing is guessed.
    /// </summary>
    private static CatalogueLanguageDetection? DeclaredLanguageDetection(string? declared)
    {
        if (string.IsNullOrWhiteSpace(declared))
        {
            return null;
        }

        var raw = declared.Trim();
        var code = raw.Split('-', '_')[0].ToLowerInvariant();
        if (EpisodeLanguageResolution.IsEnglish(code) ||
            !NeutralCultureLanguageLookup.TryResolveByCode(code, out var name))
        {
            return null;
        }

        return new CatalogueLanguageDetection(
            code,
            name,
            [
                new CatalogueLanguageSignal(
                    "declaredLanguage",
                    "YouTube audio language",
                    raw,
                    $"YouTube declares the audio language as {name}")
            ]);
    }
}
