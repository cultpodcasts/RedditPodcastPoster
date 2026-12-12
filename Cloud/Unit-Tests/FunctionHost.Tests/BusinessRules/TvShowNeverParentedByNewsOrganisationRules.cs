using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Api.Controllers;
using Api.Dtos.Extensions;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Providers;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>
/// Jon, 12 Dec 2026: TV shows are never parented by news organisations. A show that belongs to one is a NewsShow
/// (#1616). These are the permanent guards for the removal in #1761.
/// </summary>
public class TvShowNeverParentedByNewsOrganisationRules
{
    private static readonly Type[] TvShowShapes =
    [
        typeof(TvShow),
        typeof(global::Api.Dtos.TvShowDto),
        typeof(global::Api.Dtos.TvShowChangeRequest),
        typeof(global::Api.Models.TvShowChangeRequest)
    ];

    [Fact(DisplayName =
        "A TV show is never parented by a news organisation; a show that belongs to one is a NewsShow: no TV show " +
        "model, DTO or change request has a NewsOrganisationId property, by CLR name or JSON name.")]
    public void tv_show_shapes_have_no_news_organisation_id()
    {
        // Arrange
        var offending = new List<string>();

        // Act
        foreach (var type in TvShowShapes)
        {
            foreach (var property in type.GetProperties(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                var jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                if (string.Equals(property.Name, "NewsOrganisationId", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(jsonName, "newsOrganisationId", StringComparison.OrdinalIgnoreCase))
                {
                    offending.Add($"{type.FullName}.{property.Name}");
                }
            }
        }

        // Assert
        offending.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A TV show PATCH body carrying newsOrganisationId is ignored and never persisted: the unknown member is " +
        "dropped on deserialisation, and the stored TvShow and its DTO serialise with no newsOrganisationId key.")]
    public void patch_body_with_news_organisation_id_is_ignored_and_never_persisted()
    {
        // Arrange
        var options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();
        var body = $$"""{"tmdbId": 42, "newsOrganisationId": "{{Guid.NewGuid()}}"}""";
        var show = new TvShow("Some Programme");

        // Act
        var change = JsonSerializer.Deserialize<global::Api.Dtos.TvShowChangeRequest>(body)!;
        var model = change.ToModel();
        show.TmdbId = model.TmdbId;
        var storedJson = JsonSerializer.SerializeToNode(show, options)!.AsObject();
        var dtoJson = JsonSerializer.SerializeToNode(show.ToDto())!.AsObject();

        // Assert
        change.TmdbId.Should().Be(42);
        JsonSerializer.SerializeToNode(change)!.AsObject().ContainsKey("newsOrganisationId").Should().BeFalse();
        storedJson["tmdbId"]!.GetValue<int>().Should().Be(42);
        storedJson.ContainsKey("newsOrganisationId").Should().BeFalse();
        dtoJson.ContainsKey("newsOrganisationId").Should().BeFalse();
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
