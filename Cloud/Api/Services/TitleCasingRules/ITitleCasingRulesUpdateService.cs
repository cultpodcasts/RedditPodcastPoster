using Api.Models;

namespace Api.Services.TitleCasingRules;

public interface ITitleCasingRulesUpdateService
{
    Task<TitleCasingRulesUpdateResult> AddLowerCaseTermAsync(
        string language,
        TitleCasingRulesAddLowerCaseTermRequest body,
        CancellationToken cancellationToken);

    Task<TitleCasingRulesUpdateResult> DeleteLowerCaseTermAsync(
        string language,
        string term,
        CancellationToken cancellationToken);

    Task<TitleCasingRulesUpdateResult> UpsertKnownTermAsync(
        string language,
        KnownTermUpdate body,
        CancellationToken cancellationToken);

    Task<TitleCasingRulesUpdateResult> DeleteKnownTermAsync(
        string language,
        string literal,
        CancellationToken cancellationToken);

    /// <summary>What <see cref="UpsertKnownTermAsync"/> would do. Saves nothing.</summary>
    Task<KnownTermPreview> PreviewUpsertKnownTermAsync(
        string language,
        KnownTermUpdate body,
        CancellationToken cancellationToken);

    /// <summary>What <see cref="DeleteKnownTermAsync"/> would do. Saves nothing.</summary>
    Task<KnownTermPreview> PreviewDeleteKnownTermAsync(
        string language,
        string literal,
        CancellationToken cancellationToken);

    Task<TitleCasingRulesUpdateResult> AddIgnoredSubjectAsync(
        string language,
        TitleCasingRulesAddIgnoredSubjectRequest body,
        CancellationToken cancellationToken);

    Task<TitleCasingRulesUpdateResult> DeleteIgnoredSubjectAsync(
        string language,
        string term,
        CancellationToken cancellationToken);
}
