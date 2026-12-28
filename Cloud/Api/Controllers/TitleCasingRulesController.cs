using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Factories;
using Api.Handlers.TitleCasingRules;
using Azure.Diagnostics;

namespace Api.Controllers;

public class TitleCasingRulesController(
    IGetTitleCasingRulesByLanguageHandler getTitleCasingRulesByLanguageHandler,
    IPostTitleCasingRulesLowerCaseTermHandler postTitleCasingRulesLowerCaseTermHandler,
    IDeleteTitleCasingRulesLowerCaseTermHandler deleteTitleCasingRulesLowerCaseTermHandler,
    IPostTitleCasingRulesKnownTermHandler postTitleCasingRulesKnownTermHandler,
    IDeleteTitleCasingRulesKnownTermHandler deleteTitleCasingRulesKnownTermHandler,
    IPostKnownTermPreviewHandler postKnownTermPreviewHandler,
    IPostKnownTermDeletePreviewHandler postKnownTermDeletePreviewHandler,
    IPostTitleCasingRulesIgnoredSubjectHandler postTitleCasingRulesIgnoredSubjectHandler,
    IDeleteTitleCasingRulesIgnoredSubjectHandler deleteTitleCasingRulesIgnoredSubjectHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<TitleCasingRulesController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string LanguageRoute = "title-casing-rules/{language}";
    private const string LowerCaseTermsRoute = "title-casing-rules/{language}/lower-case-terms";
    private const string LowerCaseTermRoute = "title-casing-rules/{language}/lower-case-terms/{term}";
    private const string KnownTermRoute = "title-casing-rules/{language}/known-terms/{literal}";
    private const string IgnoredSubjectsRoute = "title-casing-rules/{language}/ignored-subjects";
    private const string IgnoredSubjectRoute = "title-casing-rules/{language}/ignored-subjects/{term}";

    [Function("TitleCasingRulesGetByLanguage")]
    public Task<HttpResponseData> GetByLanguage(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = LanguageRoute)]
        HttpRequestData req,
        string language,
        FunctionContext _,
        CancellationToken ct) =>
        HandleMcpReadRequest(
            req,
            "admin",
            language,
            getTitleCasingRulesByLanguageHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesPostLowerCaseTerm")]
    public Task<HttpResponseData> PostLowerCaseTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = LowerCaseTermsRoute)]
        HttpRequestData req,
        string language,
        FunctionContext _,
        [FromBody] Dtos.TitleCasingRulesAddLowerCaseTermRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesLowerCaseTermAdd(language, body.ToModel()),
            postTitleCasingRulesLowerCaseTermHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesDeleteLowerCaseTerm")]
    public Task<HttpResponseData> DeleteLowerCaseTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = LowerCaseTermRoute)]
        HttpRequestData req,
        string language,
        string term,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesLanguageTerm(language, term),
            deleteTitleCasingRulesLowerCaseTermHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesPutKnownTerm")]
    public Task<HttpResponseData> PutKnownTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = KnownTermRoute)]
        HttpRequestData req,
        string language,
        string literal,
        FunctionContext _,
        [FromBody] Dtos.KnownTermUpsertBody body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesLanguageKnownTermAdd(
                language,
                new KnownTermUpdate
                {
                    Literal = literal,
                    Pattern = body.Pattern,
                    Options = body.Options
                }),
            postTitleCasingRulesKnownTermHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesDeleteKnownTerm")]
    public Task<HttpResponseData> DeleteKnownTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = KnownTermRoute)]
        HttpRequestData req,
        string language,
        string literal,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesLanguageKnownTermDelete(language, literal),
            deleteTitleCasingRulesKnownTermHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>Query: what the PUT above would do (#2167).</summary>
    [Function("TitleCasingRulesPreviewPutKnownTerm")]
    public Task<HttpResponseData> PreviewPutKnownTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = KnownTermRoute + "/preview")]
        HttpRequestData req,
        string language,
        string literal,
        FunctionContext _,
        [FromBody] Dtos.KnownTermUpsertBody body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin", "read:mcp"],
            new TitleCasingRulesLanguageKnownTermAdd(
                language,
                new KnownTermUpdate
                {
                    Literal = literal,
                    Pattern = body.Pattern,
                    Options = body.Options
                }),
            postKnownTermPreviewHandler.Handle,
            Unauthorised,
            ct);

    /// <summary>Query: what the DELETE above would do (#2167).</summary>
    [Function("TitleCasingRulesPreviewDeleteKnownTerm")]
    public Task<HttpResponseData> PreviewDeleteKnownTerm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = KnownTermRoute + "/delete-preview")]
        HttpRequestData req,
        string language,
        string literal,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin", "read:mcp"],
            new TitleCasingRulesLanguageKnownTermDelete(language, literal),
            postKnownTermDeletePreviewHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesPostIgnoredSubject")]
    public Task<HttpResponseData> PostIgnoredSubject(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = IgnoredSubjectsRoute)]
        HttpRequestData req,
        string language,
        FunctionContext _,
        [FromBody] Dtos.TitleCasingRulesAddIgnoredSubjectRequest body,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesIgnoredSubjectAdd(language, body.ToModel()),
            postTitleCasingRulesIgnoredSubjectHandler.Handle,
            Unauthorised,
            ct);

    [Function("TitleCasingRulesDeleteIgnoredSubject")]
    public Task<HttpResponseData> DeleteIgnoredSubject(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = IgnoredSubjectRoute)]
        HttpRequestData req,
        string language,
        string term,
        FunctionContext _,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["admin"],
            new TitleCasingRulesLanguageTerm(language, term),
            deleteTitleCasingRulesIgnoredSubjectHandler.Handle,
            Unauthorised,
            ct);
}
