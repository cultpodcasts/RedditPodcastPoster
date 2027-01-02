using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SubjectsPublisherRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private Subject[] _subjects = [];
    private string _published = "";

    public SubjectsPublisherRules()
    {
        _mocker.Use(Options.Create(new ContentOptions
        {
            BucketName = _fixture.Create<string>(), HomepageKey = "h", PreProcessedHomepageKey = "p",
            SubjectsKey = "s", PeopleKey = "pe", FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d",
            SearchSuggestionsKey = "ss"
        }));
        _mocker.GetMock<ISubjectRepository>().Setup(x => x.GetAll()).Returns(() => _subjects.ToAsyncEnumerable());
        _mocker.GetMock<IAmazonS3>()
            .Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<PutObjectRequest, CancellationToken>((request, _) => _published = request.ContentBody)
            .ReturnsAsync(new PutObjectResponse());
    }

    [Fact(DisplayName =
        "Plain English rule: when subjects are published, then each entry carries its aliases and meta-subject flag, because list_subjects relays that file unchanged.")]
    public async Task publishes_aliases_and_meta_flag()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var alias = _fixture.Create<string>();
        var associated = _fixture.Create<string>();
        _subjects =
        [
            new Subject(subject) { Aliases = [alias], AssociatedSubjects = [associated], SubjectType = SubjectType.Meta }
        ];

        // Act
        await _mocker.CreateInstance<SubjectsPublisher>().PublishSubjects();

        // Assert
        using var json = JsonDocument.Parse(_published);
        var entry = json.RootElement.EnumerateArray().Single();
        entry.GetProperty("name").GetString().Should().Be(subject);
        entry.GetProperty("aliases").EnumerateArray().Select(x => x.GetString()).Should().Equal(alias);
        entry.GetProperty("isMetaSubject").GetBoolean().Should().BeTrue();
    }

    [Fact(DisplayName =
        "Plain English rule: when a subject has associated subjects, then the subjects object never carries associatedSubjects, because the object is public.")]
    public async Task never_publishes_associated_subjects()
    {
        // Arrange
        var associated = _fixture.Create<string>();
        _subjects = [new Subject(_fixture.Create<string>()) { AssociatedSubjects = [associated] }];

        // Act
        await _mocker.CreateInstance<SubjectsPublisher>().PublishSubjects();

        // Assert
        _published.Should().NotContain("associatedSubjects").And.NotContain(associated);
    }

    [Theory(DisplayName =
        "Plain English rule: when a subject has no aliases or associated subjects and is not a meta subject, then its entry is the name alone, because absent fields are left out.")]
    [InlineData(null, false)]
    [InlineData(SubjectType.Canonical, true)]
    public async Task omits_absent_fields(SubjectType? subjectType, bool emptyArrays)
    {
        // Arrange
        _subjects =
        [
            new Subject(_fixture.Create<string>())
            {
                SubjectType = subjectType,
                Aliases = emptyArrays ? [] : null,
                AssociatedSubjects = emptyArrays ? [] : null
            }
        ];

        // Act
        await _mocker.CreateInstance<SubjectsPublisher>().PublishSubjects();

        // Assert
        using var json = JsonDocument.Parse(_published);
        json.RootElement.EnumerateArray().Single().EnumerateObject().Select(x => x.Name).Should().Equal("name");
    }
}
