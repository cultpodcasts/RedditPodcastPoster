using System.Reflection;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

public class CatchAllRouteGuardRules
{
    // Typed GET routes their catch-all hands on to. Add a route here only with that hand-on and its own test.
    private static readonly string[] HandedOn =
        [
            "NewsOrganisationShowsGet", "PodcastGetWithEpisodeId", "PodcastIndexBacklogPreview",
            "PodcastIndexBacklogStatus", "PodcastKindTransferStatus", "PodcastMergePreview",
            "PodcastMergeStatus"
        ];

    [Fact(DisplayName =
        "A typed GET route that sorts after a catch-all on the same prefix is handed on by that catch-all, because the " +
        "host tries routes in function-name order and the catch-all would swallow it (#1629, #1943, #2067).")]
    public void no_typed_get_route_is_swallowed_by_a_catch_all()
    {
        // Arrange
        var routes = typeof(global::Api.BaseHttpFunction).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods())
            .Select(x => (
                x.GetCustomAttribute<FunctionAttribute>()?.Name,
                Trigger: x.GetParameters()
                    .Select(p => p.GetCustomAttribute<HttpTriggerAttribute>())
                    .FirstOrDefault(t => t is not null)))
            .Where(x => x.Name is not null && x.Trigger?.Route is not null &&
                        x.Trigger.Methods!.Contains("get", StringComparer.OrdinalIgnoreCase))
            .Select(x => (Name: x.Name!, Route: x.Trigger!.Route!))
            .ToArray();

        // Act
        var swallowed = routes
            .Where(x => x.Route.Contains("{*", StringComparison.Ordinal))
            .SelectMany(catchAll => routes.Where(typed =>
                typed.Name != catchAll.Name &&
                typed.Route.StartsWith(
                    catchAll.Route[..catchAll.Route.IndexOf("{*", StringComparison.Ordinal)],
                    StringComparison.OrdinalIgnoreCase) &&
                string.CompareOrdinal(typed.Name, catchAll.Name) > 0))
            .Select(x => x.Name)
            .Distinct();

        // Assert
        swallowed.Should().BeEquivalentTo(HandedOn);
    }
}
