using FluentAssertions;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

/// <summary>Who is writing, for the playable audit log (slice 2 of #1937).</summary>
public class AuditActorRules
{
    [Theory(DisplayName = "A host writes as its own task; an unknown host and the Indexer as a whole write unattributed.")]
    [InlineData("Api", AuditTaskNames.ApiInternalJob)]
    [InlineData("Discovery", AuditTaskNames.DiscoveryFunction)]
    [InlineData("Poster", AuditTaskNames.Poster)]
    [InlineData("Index", AuditTaskNames.IndexConsole)]
    [InlineData("Indexer", null)]
    [InlineData("SomethingElse", null)]
    public void host_task(string host, string? task)
    {
        // Arrange
        var accessor = new AuditActorAccessor(host);

        // Act
        var actor = accessor.Current;

        // Assert
        actor?.Task.Should().Be(task);
        (actor is null).Should().Be(task is null);
    }

    [Fact(DisplayName = "A narrower actor holds until its scope ends, and the previous one returns.")]
    public async Task scope_is_restored()
    {
        // Arrange
        var accessor = new AuditActorAccessor("Api");

        // Act
        AuditActor? inside;
        using (AuditActorAccessor.Begin(AuditActor.Person("auth0|someone")))
        {
            await Task.Yield();
            inside = accessor.Current;
        }

        // Assert
        inside.Should().Be(AuditActor.Person("auth0|someone"));
        accessor.Current.Should().Be(AuditActor.System(AuditTaskNames.ApiInternalJob));
    }

    [Fact(DisplayName = "A system task never replaces a person: what a curator's request sets off stays theirs.")]
    public void a_person_is_not_replaced()
    {
        // Arrange
        var accessor = new AuditActorAccessor("Api");
        var person = AuditActor.Person("auth0|curator");

        // Act
        using var request = AuditActorAccessor.Begin(person);
        using var task = AuditActorAccessor.Begin(AuditActor.System(AuditTaskNames.SocialPostTweet));
        using var refined = AuditActorAccessor.Refine(
            AuditTaskNames.SocialPostCatalogue, AuditTaskNames.SocialPostTweet);

        // Assert
        accessor.Current.Should().Be(person);
    }

    [Theory(DisplayName =
        "A task is narrowed only from the tasks it is part of, so a console tool keeps its own name.")]
    [InlineData(AuditTaskNames.IndexerEnrichment, AuditTaskNames.IndexerPodcastMerge)]
    [InlineData(AuditTaskNames.IndexConsole, AuditTaskNames.IndexConsole)]
    public void refine_only_from_listed(string running, string expected)
    {
        // Arrange
        var accessor = new AuditActorAccessor(null);
        using var outer = AuditActorAccessor.Begin(AuditActor.System(running));

        // Act
        using var refined = AuditActorAccessor.Refine(
            AuditTaskNames.IndexerPodcastMerge, AuditTaskNames.IndexerEnrichment);

        // Assert
        accessor.Current!.Task.Should().Be(expected);
    }
}
