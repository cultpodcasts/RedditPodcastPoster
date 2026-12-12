using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Api.Controllers;
using Api.Dtos.Extensions;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.News;
using Api.Services.TvShows;
using FluentAssertions;
using FunctionHost.Tests.Api.Services;
using FunctionHost.Tests.Api.Services.TvShows;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.Tmdb.Models;
using Xunit;
using TvShowChangeRequestBody = global::Api.Dtos.TvShowChangeRequest;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>
/// Jon, 12 Dec 2026: TV shows are never parented by news organisations. A show that belongs to one is a NewsShow
/// (#1616). These are the permanent guards for the removal in #1761.
/// </summary>
public class TvShowNeverParentedByNewsOrganisationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();
    private TvShow? _saved;

    /// <summary>
    /// The TV show to NewsShow move: its newsOrganisationId names the TARGET organisation of the NewsShow it
    /// creates, not a parent of the TV show.
    /// </summary>
    private const string AllowedMovePrefix = "TvShowNewsShowMove";

    private static IEnumerable<Type> TvShowTypes() =>
        new[] { typeof(TvShow).Assembly, typeof(NewsOrganisationController).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.Name.StartsWith("TvShow", StringComparison.Ordinal) &&
                           !type.Name.StartsWith(AllowedMovePrefix, StringComparison.Ordinal) &&
                           !type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false));

    [Fact(DisplayName =
        "A TV show is never parented by a news organisation; a show that belongs to one is a NewsShow: no TV show " +
        "type in the Models or Api assemblies (model, DTO, change request, result, any TvShow* type except the " +
        "TvShowNewsShowMove* target-organisation types) has a NewsOrganisationId property or field, by CLR name or JSON name.")]
    public void tv_show_types_have_no_news_organisation_id()
    {
        // Arrange
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                 BindingFlags.Static | BindingFlags.DeclaredOnly;
        var types = TvShowTypes().ToList();
        var offending = new List<string>();

        // Act
        foreach (var type in types)
        {
            var members = type.GetProperties(all).Cast<MemberInfo>().Concat(type.GetFields(all));
            foreach (var member in members)
            {
                var jsonName = member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                if (string.Equals(member.Name, "NewsOrganisationId", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(jsonName, "newsOrganisationId", StringComparison.OrdinalIgnoreCase))
                {
                    offending.Add($"{type.FullName}.{member.Name}");
                }
            }
        }

        // Assert
        types.Should().Contain(new[]
        {
            typeof(TvShow), typeof(global::Api.Dtos.TvShowDto), typeof(TvShowChangeRequestBody),
            typeof(global::Api.Models.TvShowChangeRequest)
        });
        offending.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A TV show PATCH body carrying newsOrganisationId is ignored and never persisted: the unknown member is " +
        "dropped on deserialisation, UpdateAsync still applies the other fields, and the saved TvShow serialises " +
        "with no newsOrganisationId key.")]
    public async Task patch_body_with_news_organisation_id_is_ignored_and_never_persisted()
    {
        // Arrange
        var options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();
        _mocker.Use(NullLogger<TvShowService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<ITvShowRepository>().SetupSaveViaReplace(show => _saved = show);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns(() => new List<TvShowEpisode>().ToAsyncEnumerable());
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchTvShowAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TmdbShowMetadata?)null);
        var show = new TvShow("Some Programme") { Id = _fixture.CreateGuid(), ImdbId = "tt0000001" };
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(show.Id)).ReturnsAsync(show);
        var body = $$"""{"tmdbId": 42, "newsOrganisationId": "{{_fixture.CreateGuid()}}"}""";
        var change = JsonSerializer.Deserialize<TvShowChangeRequestBody>(body)!;

        // Act
        var result = await _mocker.CreateInstance<TvShowService>()
            .UpdateAsync(new TvShowChangeRequestWrapper(show.Id, change.ToModel()), CancellationToken.None);

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved.Should().NotBeNull();
        _saved!.TmdbId.Should().Be(42);
        _saved.ImdbId.Should().Be("tt0000001");
        var saved = JsonSerializer.SerializeToNode(_saved, options)!.AsObject();
        saved["tmdbId"]!.GetValue<int>().Should().Be(42);
        saved.ContainsKey("newsOrganisationId").Should().BeFalse();
        JsonSerializer.SerializeToNode(_saved.ToDto())!.AsObject().ContainsKey("newsOrganisationId").Should().BeFalse();
    }

    [Fact(DisplayName =
        "GET newsorganisation/{id}/tvshows is not a news organisation lookup: the catch-all route passes " +
        "\"{id}/tvshows\" as an identifier, which is NotFound and never reads the organisation by that id.")]
    public async Task old_tvshows_url_is_not_found_and_does_not_resolve_the_organisation()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        _mocker.Use(NullLogger<NewsOrganisationService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<System.Linq.Expressions.Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => new List<NewsOrganisation>().ToAsyncEnumerable());
        var identifier = $"{organisationId}/tvshows";

        // Act
        var result = await _mocker.CreateInstance<NewsOrganisationService>()
            .GetAsync(identifier, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsOrganisationGetStatus.NotFound);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Verify(r => r.GetNewsOrganisation(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "GET newsorganisation/{id}/tvshows answers 404: the news organisation get handler turns the NotFound " +
        "lookup of \"{id}/tvshows\" into a 404 response.")]
    public async Task old_tvshows_url_handler_answers_404()
    {
        // Arrange
        var identifier = $"{_fixture.CreateGuid()}/tvshows";
        _mocker.Use(NullLogger<GetNewsOrganisationHandler>.Instance);
        _mocker.GetMock<INewsOrganisationService>()
            .Setup(s => s.GetAsync(identifier, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NewsOrganisationGetResult(NewsOrganisationGetStatus.NotFound));
        var ctx = _mocker.GetMock<IHandlerContext>();

        // Act
        await _mocker.CreateInstance<GetNewsOrganisationHandler>().Handle(ctx.Object, identifier, CancellationToken.None);

        // Assert
        ctx.Verify(c => c.NotFound(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        ctx.Verify(c => c.Ok(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "The news organisation TV shows route no longer exists: no NewsOrganisationController action binds a " +
        "route for TV shows, because a TV show is never parented by a news organisation.")]
    public void news_organisation_tvshows_route_is_gone()
    {
        // Arrange
        var routes = typeof(NewsOrganisationController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetParameters())
            .Select(parameter => parameter.GetCustomAttribute<HttpTriggerAttribute>())
            .Where(trigger => trigger is not null)
            .Select(trigger => trigger!.Route)
            .ToList();

        // Act
        var tvShowRoutes = routes.Where(route =>
            route!.Contains("tvshow", StringComparison.OrdinalIgnoreCase)).ToList();

        // Assert
        routes.Should().NotBeEmpty();
        tvShowRoutes.Should().BeEmpty();
        typeof(NewsOrganisationController).Assembly.GetTypes()
            .Where(type => type.Name.Contains("NewsOrganisationTvShows", StringComparison.Ordinal))
            .Should().BeEmpty();
    }
}
