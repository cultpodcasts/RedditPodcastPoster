using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Api.Contracts;
using FluentAssertions;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.HomePage;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>A playable's <c>auditLog</c> is never published (#1937 slice 3).</summary>
public class AuditLogPublicationRules
{
    private readonly DomainTestFixture _fixture = new();

    /// <summary>Everything the Api answers with or takes, and what search and the homepage are built as.</summary>
    private static IEnumerable<Type> OutwardTypes() =>
        typeof(ExportContractAttribute).Assembly.GetTypes()
            .Where(x => x.GetCustomAttribute<ExportContractAttribute>() is not null ||
                        x.Namespace?.StartsWith("Api.Dtos", StringComparison.Ordinal) == true)
            .Where(x => x is {IsEnum: false, IsGenericTypeDefinition: false})
            .Concat([typeof(EpisodeSearchRecord), typeof(D1SearchDocument), typeof(HomePageModel)]);

    private static IEnumerable<Type> Carried(Type type)
    {
        if (type.IsArray)
        {
            return [type.GetElementType()!];
        }

        return type.IsGenericType ? type.GetGenericArguments() : [type];
    }

    [Fact(DisplayName =
        "No exported or public type, search document or homepage has an auditLog, or holds a stored playable that " +
        "would bring one with it.")]
    public void no_outward_type_can_carry_the_history()
    {
        // Arrange
        var pending = new Stack<Type>(OutwardTypes());
        var seen = new HashSet<Type>();
        var leaks = new List<string>();

        // Act
        while (pending.TryPop(out var type))
        {
            if (!seen.Add(type) || type.Assembly == typeof(string).Assembly)
            {
                continue;
            }

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                         .Where(x => x.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition !=
                                     JsonIgnoreCondition.Always))
            {
                var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;
                if (name.Equals("auditLog", StringComparison.OrdinalIgnoreCase))
                {
                    leaks.Add($"{type.Name}.{property.Name}");
                }

                foreach (var carried in Carried(property.PropertyType))
                {
                    var inner = Nullable.GetUnderlyingType(carried) ?? carried;
                    if (typeof(IPlayable).IsAssignableFrom(inner) || inner == typeof(AuditRecord))
                    {
                        leaks.Add($"{type.Name}.{property.Name} holds {inner.Name}");
                    }
                    else if (!inner.IsEnum && !typeof(IEnumerable).IsAssignableFrom(inner))
                    {
                        pending.Push(inner);
                    }
                }
            }
        }

        // Assert
        seen.Should().HaveCountGreaterThan(3);
        leaks.Should().BeEmpty();
    }

    private List<AuditRecord> History(string marker) =>
    [
        new()
        {
            At = DomainTestFixture.UtcAtTime(-1, _fixture.CreateNonMidnightTimeOfDay()),
            Actor = new AuditRecordActor {Kind = "person", Subject = marker},
            Op = "update"
        }
    ];

    [Fact(DisplayName = "A search document built from a playable with a history holds none of it, for every kind.")]
    public void search_documents_hold_no_history()
    {
        // Arrange
        var marker = _fixture.CreateGuid().ToString("N");
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e => e.AuditLog = History(marker));
        var tvEpisode = new TvShowEpisode {Title = _fixture.CreateTitle(), AuditLog = History(marker)};
        var report = new NewsReport {Title = _fixture.CreateTitle(), AuditLog = History(marker)};
        var film = new Film(_fixture.CreateTitle()) {AuditLog = History(marker)};

        // Act
        var documents = new[]
        {
            D1SearchDocuments.For(podcast, episode),
            D1SearchDocuments.For(tvEpisode),
            D1SearchDocuments.For(report),
            D1SearchDocuments.For(film)
        };

        // Assert
        JsonSerializer.Serialize(documents).Should().NotContain(marker).And.NotContain("auditLog");
    }
}
