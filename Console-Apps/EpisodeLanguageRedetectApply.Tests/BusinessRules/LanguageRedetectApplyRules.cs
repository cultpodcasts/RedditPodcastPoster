using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using EpisodeLanguageRedetectReport;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Languages;
using Xunit;

namespace EpisodeLanguageRedetectApply.Tests.BusinessRules;

public sealed class LanguageRedetectApplyRules : IDisposable
{
    // Synthetic Swahili function words, so real evidence scoring sees strong evidence for a mocked "sw" detection.
    private const string StrongSwahili = "kwa katika hiyo yake lakini hii";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly string _directory = Directory.CreateTempSubdirectory("redetect-apply").FullName;
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private readonly Dictionary<Guid, Episode> _episodes = new();

    public LanguageRedetectApplyRules()
    {
        _podcast = _fixture.CreatePodcast(p => p.Language = null);
        _mocker.GetMock<IPodcastRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(new[] { _podcast }.ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetEpisode(_podcast.Id, It.IsAny<Guid>()))
            .ReturnsAsync((Guid _, Guid id) => _episodes.GetValueOrDefault(id));
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Setup(c => c.HasToken).Returns(true);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri _, Guid _, Guid id, string? language, CancellationToken _) =>
            {
                _episodes[id].Language = language;
                return true;
            });
        _mocker.Use<TimeProvider>(new FixedTime(_now));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    public void Dispose() => Directory.Delete(_directory, true);

    private string PlanFile => Path.Combine(_directory, "plan.json");
    private string RevertFile(LanguagePlan plan) =>
        Path.Combine(_directory, $"plan.revert-{plan.ApprovalPhrase().Split(' ')[^1]}.json");

    private string Backup => Path.Combine(_directory, "dump");

    private Episode GivenEpisode(string? language = null)
    {
        var episode = new Episode
        {
            Id = Guid.NewGuid(), PodcastId = _podcast.Id, Title = "Title " + Guid.NewGuid(),
            Description = StrongSwahili, Language = language
        };
        _episodes[episode.Id] = episode;
        return episode;
    }

    private void GivenDetection(string code)
    {
        _mocker.GetMock<ICatalogueLanguageDetector>()
            .Setup(d => d.Detect(It.IsAny<CatalogueLanguageTexts>()))
            .Returns(new CatalogueLanguageDetection(code, code,
                [new CatalogueLanguageSignal("episodeTitle", "Episode title", "x", $"Matched {code} words: a, b")]));
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetByPodcastId(_podcast.Id, It.IsAny<Expression<Func<Episode, bool>>>(),
                It.IsAny<Expression<Func<Episode, EpisodeLanguageRow>>>()))
            .Returns(_episodes.Values.Select(e => new EpisodeLanguageRow
                { Id = e.Id, Title = e.Title, Description = e.Description, Language = e.Language }).ToAsyncEnumerable());
    }

    private LanguagePlan GivenPlan(string? newLanguage, params Episode[] episodes)
    {
        var plan = new LanguagePlan(false, episodes.Select(e => new LanguagePlanItem(
            _podcast.Id, _podcast.Name, e.Id, e.Title, e.Description, e.Language, newLanguage, "evidence")).ToList());
        File.WriteAllText(PlanFile, plan.ToJson());
        return plan;
    }

    private void GivenBackup(params Episode[] episodes)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Backup, "episode")).FullName;
        foreach (var episode in episodes)
        {
            var file = Path.Combine(folder, $"{episode.Id}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(episode));
            File.SetLastWriteTimeUtc(file, _now.UtcDateTime.AddHours(-1));
        }
    }

    private async Task<(int Exit, string Output)> Run(Action<LanguageApplyRequest>? customise = null)
    {
        var request = new LanguageApplyRequest { Plan = PlanFile };
        customise?.Invoke(request);
        _mocker.Use(_mocker.CreateInstance<LanguageRedetectClassifier>());
        var output = new StringWriter();
        var exit = await _mocker.CreateInstance<LanguageApplyProcessor>().Run(request, output);
        return (exit, output.ToString());
    }

    private Task<(int Exit, string Output)> Apply(LanguagePlan plan, Action<LanguageApplyRequest>? customise = null) =>
        Run(r =>
        {
            r.Apply = true;
            r.Approval = plan.ApprovalPhrase();
            r.BackupDirectory = Backup;
            customise?.Invoke(r);
        });

    private void VerifyNothingWritten()
    {
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Verify(
            c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()), Times.Never);
        VerifyNoCosmosWrite();
    }

    private void VerifyNoCosmosWrite()
    {
        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Verify(r => r.Save(It.IsAny<Episode>()), Times.Never);
        episodes.Verify(r => r.Save(It.IsAny<IEnumerable<Episode>>()), Times.Never);
        episodes.Verify(r => r.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(r => r.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName =
        "A plan holds only authoritative disagreements in the asked-for language, and making it writes nothing to " +
        "the catalogue, because a curator reviews every episode before any write (#1966).")]
    public async Task plan_holds_authoritative_rows_only_and_writes_nothing()
    {
        // Arrange
        var english = GivenEpisode();
        var alreadySwahili = GivenEpisode("sw");
        GivenDetection("sw");

        // Act
        var (exit, _) = await Run(r => { r.Podcasts = [_podcast.Name]; r.Languages = ["sw"]; });

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        var item = LanguagePlan.FromJson(File.ReadAllText(PlanFile)).Items.Should().ContainSingle().Subject;
        item.EpisodeId.Should().Be(english.Id).And.NotBe(alreadySwahili.Id);
        item.OldLanguage.Should().BeNull();
        item.NewLanguage.Should().Be("sw");
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "A plan cannot target a language whose word list has no native review, because those detections are not " +
        "authoritative.")]
    public async Task plan_refuses_an_unreviewed_language()
    {
        // Arrange
        GivenEpisode();
        GivenDetection("st");

        // Act
        var (exit, _) = await Run(r => { r.Podcasts = [_podcast.Name]; r.Languages = ["st"]; });

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        File.Exists(PlanFile).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A plan needs named podcasts, so there is no catalogue-wide apply.")]
    public async Task plan_needs_a_podcast()
    {
        // Arrange
        GivenEpisode();

        // Act
        var (exit, _) = await Run(r => r.Languages = ["sw"]);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        File.Exists(PlanFile).Should().BeFalse();
    }

    [Fact(DisplayName =
        "Without --apply a plan is only dry-run: nothing is written to the catalogue, a revert file holds the old " +
        "values and the approval phrase for that exact list is printed.")]
    public async Task dry_run_is_the_default()
    {
        // Arrange
        var plan = GivenPlan("sw", GivenEpisode());

        // Act
        var (exit, output) = await Run();

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        output.Should().Contain("DRY RUN").And.Contain(plan.ApprovalPhrase()).And.Contain("1 of 1 would change");
        var revert = LanguagePlan.FromJson(File.ReadAllText(RevertFile(plan)));
        revert.Revert.Should().BeTrue();
        revert.Items.Single().NewLanguage.Should().BeNull();
        revert.Items.Single().OldLanguage.Should().Be("sw");
        VerifyNothingWritten();
    }

    [Theory(DisplayName =
        "Apply is refused unless the approval phrase is the one printed for exactly this plan, because Jon approves " +
        "a named batch.")]
    [InlineData(null)]
    [InlineData("yes")]
    [InlineData("APPLY-LANGUAGE 1 000000000000")]
    public async Task apply_needs_the_plans_approval_phrase(string? approval)
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);

        // Act
        var (exit, _) = await Apply(plan, r => r.Approval = approval);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Theory(DisplayName =
        "Apply is refused without a backup made in the last 12 hours that holds every planned episode, so the old " +
        "documents can always be restored.")]
    [InlineData(false, 0)]
    [InlineData(true, 13)]
    public async Task apply_needs_a_fresh_backup(bool hasFile, int ageHours)
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(hasFile ? [episode] : []);
        if (hasFile)
        {
            File.SetLastWriteTimeUtc(Path.Combine(Backup, "episode", $"{episode.Id}.json"),
                _now.UtcDateTime.AddHours(-ageHours));
        }

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "Apply is refused when one podcast has more changes than the cap, to keep a batch small enough to review.")]
    public async Task apply_is_capped_per_podcast()
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var plan = GivenPlan("sw", first, second);
        GivenBackup(first, second);

        // Act
        var (exit, _) = await Apply(plan, r => r.MaxPerPodcast = 1);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "An approved apply sets only the episode language through the curator route and never saves an episode or " +
        "podcast directly, so no show default changes.")]
    public async Task apply_patches_the_language_through_the_curator_route_only()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        output.Should().Contain("1 written and read back");
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Verify(c => c.SetLanguage(
            It.IsAny<Uri>(), _podcast.Id, episode.Id, "sw", It.IsAny<CancellationToken>()), Times.Once);
        File.Exists(RevertFile(plan)).Should().BeTrue();
        VerifyNoCosmosWrite();
    }

    [Fact(DisplayName =
        "An episode whose language changed since the plan was made is skipped, so a curator's later edit is kept.")]
    public async Task apply_skips_an_episode_changed_since_the_plan()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        episode.Language = "fr";

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        output.Should().Contain("changed since the plan");
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "Apply stops at the first write that the read-back does not confirm, so a failing route cannot run through " +
        "the whole batch.")]
    public async Task apply_stops_when_the_read_back_does_not_confirm()
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var plan = GivenPlan("sw", first, second);
        GivenBackup(first, second);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitFailed);
        output.Should().Contain("STOPPED");
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Verify(c => c.SetLanguage(
            It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "Dry-running an edited plan leaves the earlier revert file in place, so old values already needed are kept.")]
    public async Task an_edited_plan_keeps_the_earlier_revert_file()
    {
        // Arrange
        var first = GivenPlan("sw", GivenEpisode(), GivenEpisode());
        await Run();

        // Act
        var second = GivenPlan("sw", GivenEpisode());
        await Run();

        // Assert
        LanguagePlan.FromJson(File.ReadAllText(RevertFile(first))).Items.Should().HaveCount(2);
        File.Exists(RevertFile(second)).Should().BeTrue();
    }

    [Fact(DisplayName =
        "A revert plan puts the old language back, with null meaning English, after its own approval phrase.")]
    public async Task revert_restores_english_as_null()
    {
        // Arrange
        var episode = GivenEpisode("sw");
        var revert = new LanguagePlan(false,
                [new LanguagePlanItem(_podcast.Id, _podcast.Name, episode.Id, episode.Title, "", null, "sw", "")])
            .Reversed();
        File.WriteAllText(PlanFile, revert.ToJson());

        // Act
        var (exit, _) = await Apply(revert, r => r.BackupDirectory = null);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        revert.ApprovalPhrase().Should().StartWith("REVERT-LANGUAGE 1 ");
        episode.Language.Should().BeNull();
        VerifyNoCosmosWrite();
    }

    [Theory(DisplayName =
        "The curator route is sent only the lang field with the bearer token, and English is sent as an empty string " +
        "because the route stores that as null.")]
    [InlineData("sw", "sw")]
    [InlineData(null, "")]
    public async Task client_sends_only_the_language(string? language, string sent)
    {
        // Arrange
        var token = Guid.NewGuid().ToString("N");
        var handler = new RecordingHandler();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["curator:token"] = token })
            .Build();
        var sut = new CuratorEpisodeLanguageClient(new HttpClient(handler), configuration);
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();

        // Act
        var accepted = await sut.SetLanguage(
            new Uri("https://api.example.test/"), podcastId, episodeId, language, CancellationToken.None);

        // Assert
        accepted.Should().BeTrue();
        handler.Method.Should().Be(HttpMethod.Patch);
        handler.Url!.AbsolutePath.Should().Be($"/episode/{podcastId}/{episodeId}");
        handler.Token.Should().Be(token);
        handler.Body.Should().Be($"{{\"lang\":\"{sent}\"}}");
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Url { get; private set; }
        public string? Token { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Url = request.RequestUri;
            Token = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
