using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using EpisodeLanguageRedetectReport;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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
                return Written();
            });
        _mocker.Use<TimeProvider>(new FixedTime(_now));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    public void Dispose() => Directory.Delete(_directory, true);

    private string PlanFile => Path.Combine(_directory, "plan.json");
    private string[] Records(string kind) =>
        Directory.GetFiles(_directory, $"plan.{kind}-*.json").Order(StringComparer.Ordinal).ToArray();

    private static LanguagePlan Load(string file) => LanguagePlan.FromJson(File.ReadAllText(file));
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
            .Returns((Guid _, Expression<Func<Episode, bool>> where, Expression<Func<Episode, EpisodeLanguageRow>> select) =>
                _episodes.Values.AsQueryable().Where(where).Select(select).ToArray().ToAsyncEnumerable());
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

    private Task<(int Exit, string Output)> Revert(string record)
    {
        File.Copy(record, PlanFile, true);
        return Apply(Load(record));
    }

    private void GivenWriteOutcome(Guid? refused, bool accepted) =>
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri _, Guid _, Guid id, string? language, CancellationToken _) =>
            {
                if (!accepted && id == refused)
                {
                    return Refused();
                }

                _episodes[id].Language = language;
                return Written();
            });

    private static LanguageWriteResult Written(string? indexerState = "Executed") => new(true, 202, indexerState);

    private static LanguageWriteResult Refused(int status = 404) => new(false, status);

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
        "A plan holds only authoritative disagreements in the asked-for language, never a weak one or a removed " +
        "episode, and making it writes nothing to the catalogue (#1966).")]
    public async Task plan_holds_authoritative_rows_only_and_writes_nothing()
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var weak = GivenEpisode();
        weak.Description = "na ya";
        var removed = GivenEpisode();
        removed.Removed = true;
        GivenEpisode("sw");
        GivenDetection("sw");

        // Act
        var (exit, _) = await Run(r => { r.Podcasts = [_podcast.Name]; r.Languages = ["sw"]; });

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        var items = Load(PlanFile).Items;
        items.Select(i => i.EpisodeId).Should().BeEquivalentTo([first.Id, second.Id]);
        items.Should().OnlyContain(i => i.OldLanguage == null && i.NewLanguage == "sw");
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "A plan naming a removed podcast is refused and no plan file is written, so no language write is approved " +
        "for it unawares (#2079).")]
    public async Task plan_refuses_a_removed_podcast()
    {
        // Arrange
        _podcast.Removed = true;
        GivenEpisode();
        GivenDetection("sw");

        // Act
        var (exit, output) = await Run(r => { r.Podcasts = [_podcast.Name]; r.Languages = ["sw"]; });

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        output.Should().Contain("removed");
        File.Exists(PlanFile).Should().BeFalse();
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
        "Without --apply a plan is only dry-run: nothing is written to the catalogue, no revert record is made and " +
        "the approval phrase for that exact list is printed.")]
    public async Task dry_run_is_the_default()
    {
        // Arrange
        var plan = GivenPlan("sw", GivenEpisode());

        // Act
        var (exit, output) = await Run();

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        output.Should().Contain("DRY RUN").And.Contain(plan.ApprovalPhrase()).And.Contain("1 of 1 would change");
        Records("revert").Should().BeEmpty();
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
        Records("revert").Should().ContainSingle();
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
            .ReturnsAsync(Written());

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
        "The revert record holds only what the run wrote, so an episode a curator had already set keeps that " +
        "language when the record is reverted.")]
    public async Task revert_leaves_a_curators_own_change()
    {
        // Arrange
        var byTool = GivenEpisode();
        var byCurator = GivenEpisode();
        var plan = GivenPlan("sw", byTool, byCurator);
        GivenBackup(byTool, byCurator);
        byCurator.Language = "sw";
        await Apply(plan);
        var record = Records("revert").Single();

        // Act
        var (exit, _) = await Revert(record);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        Load(record).Items.Select(i => i.EpisodeId).Should().Equal(byTool.Id);
        byTool.Language.Should().BeNull();
        byCurator.Language.Should().Be("sw");
    }

    [Fact(DisplayName =
        "A run that stopped and was run again keeps each run's record, so reverting them restores every episode " +
        "either run wrote.")]
    public async Task revert_covers_a_partial_stop_and_rerun()
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var plan = GivenPlan("sw", first, second);
        GivenBackup(first, second);
        GivenWriteOutcome(second.Id, accepted: false);
        var (stopped, _) = await Apply(plan);
        GivenWriteOutcome(null, accepted: true);
        await Apply(plan);
        var records = Records("revert");

        // Act
        foreach (var record in records)
        {
            await Revert(record);
        }

        // Assert
        stopped.Should().Be(LanguageApplyProcessor.ExitFailed);
        records.Should().HaveCount(2);
        records.SelectMany(r => Load(r).Items).Select(i => i.EpisodeId).Should().BeEquivalentTo([first.Id, second.Id]);
        first.Language.Should().BeNull();
        second.Language.Should().BeNull();
    }

    [Theory(DisplayName =
        "A refused, failed or timed-out write stops the run with a STOPPED line; a write that may have landed stays " +
        "in the record and a refused one does not.")]
    [InlineData("refused", 0)]
    [InlineData("failed", 1)]
    [InlineData("timeout", 1)]
    public async Task a_write_that_does_not_succeed_stops_the_run(string outcome, int recorded)
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var plan = GivenPlan("sw", first, second);
        GivenBackup(first, second);
        var setup = _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()));
        if (outcome == "refused")
        {
            setup.ReturnsAsync(Refused());
        }
        else
        {
            setup.ThrowsAsync(outcome == "failed" ? new HttpRequestException("down") : new TaskCanceledException("slow"));
        }

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitFailed);
        output.Should().Contain("STOPPED").And.Contain("0 written before it");
        Records("revert").SelectMany(r => Load(r).Items).Should().HaveCount(recorded);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Verify(c => c.SetLanguage(
            It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "A revert puts the old language back, with null meaning English, after its own approval phrase, and writes " +
        "a record that applies it again.")]
    public async Task revert_restores_english_and_records_a_redo()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        await Apply(plan);
        var record = Records("revert").Single();

        // Act
        var (exit, _) = await Revert(record);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        Load(record).ApprovalPhrase().Should().StartWith("REVERT-LANGUAGE 1 ");
        episode.Language.Should().BeNull();
        var redo = Load(Records("redo").Single());
        redo.Revert.Should().BeFalse();
        redo.Items.Single().NewLanguage.Should().Be("sw");
        VerifyNoCosmosWrite();
    }

    [Fact(DisplayName =
        "A revert may use the apply's dump however old it is, but is refused when the dump does not hold the " +
        "language being restored, so a hand-made revert file cannot set any language.")]
    public async Task revert_needs_the_dump_that_holds_the_restored_language()
    {
        // Arrange
        var episode = GivenEpisode("sw");
        var forged = new LanguagePlan(true,
            [new LanguagePlanItem(_podcast.Id, _podcast.Name, episode.Id, episode.Title, "", "sw", "fr", "")]);
        File.WriteAllText(PlanFile, forged.ToJson());
        GivenBackup(episode);

        // Act
        var (exit, output) = await Apply(forged);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        output.Should().Contain("The backup holds");
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "Apply is refused when the backup holds a different language from the one the plan replaces.")]
    public async Task apply_needs_a_backup_that_matches_the_old_language()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        episode.Language = "fr";
        GivenBackup(episode);
        episode.Language = null;

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName =
        "An approval phrase is bound to the exact list: after one item changes, with the same count, the old phrase " +
        "is refused.")]
    public async Task an_old_phrase_is_refused_after_the_plan_changes()
    {
        // Arrange
        var episode = GivenEpisode();
        var approved = GivenPlan("sw", episode);
        GivenPlan("fr", episode);
        GivenBackup(episode);

        // Act
        var (exit, _) = await Apply(approved);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName = "Apply is refused without a curator token.")]
    public async Task apply_needs_a_token()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>().Setup(c => c.HasToken).Returns(false);

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName = "Apply is refused for a non-https API, because the token is sent to it.")]
    public async Task apply_needs_https()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);

        // Act
        var (exit, _) = await Apply(plan, r => r.Api = "http://api.example.test");

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Theory(DisplayName =
        "A hand-edited plan cannot set an unreviewed language, English or a code the detector never returns.")]
    [InlineData("da")]
    [InlineData("st")]
    [InlineData("en")]
    [InlineData("xx")]
    [InlineData(null)]
    public async Task apply_refuses_a_language_it_does_not_set(string? language)
    {
        // Arrange
        var episode = GivenEpisode("fr");
        var plan = GivenPlan(language, episode);
        GivenBackup(episode);

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Fact(DisplayName = "A plan that lists an episode twice is refused.")]
    public async Task apply_refuses_a_duplicate_episode()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode, episode);
        GivenBackup(episode);

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitRefused);
        VerifyNothingWritten();
    }

    [Theory(DisplayName = "Apply skips an episode that is removed or already in the target language, without writing.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task apply_skips_removed_and_already_set(bool removed)
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        episode.Removed = removed;
        episode.Language = removed ? null : "sw";

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        output.Should().Contain("1 skipped");
        Records("revert").Should().BeEmpty();
        VerifyNothingWritten();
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
        var sut = new CuratorEpisodeLanguageClient(
            new HttpClient(handler), Options.Create(new CuratorOptions { Token = token }));
        var podcastId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();

        // Act
        var accepted = await sut.SetLanguage(
            new Uri("https://api.example.test/"), podcastId, episodeId, language, CancellationToken.None);

        // Assert
        accepted.Accepted.Should().BeTrue();
        handler.Method.Should().Be(HttpMethod.Patch);
        handler.Url!.AbsolutePath.Should().Be($"/episode/{podcastId}/{episodeId}");
        handler.Token.Should().Be(token);
        handler.Body.Should().Be($"{{\"lang\":\"{sent}\"}}");
    }

    [Theory(DisplayName =
        "Only a 4xx answer is a refusal, because the route did not take the write.")]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task client_reports_a_4xx_as_refused(HttpStatusCode status)
    {
        // Arrange
        var sut = CreateClient(new RecordingHandler { Status = status });

        // Act
        var accepted = await sut.SetLanguage(
            new Uri("https://api.example.test/"), Guid.NewGuid(), Guid.NewGuid(), "sw", CancellationToken.None);

        // Assert
        accepted.Accepted.Should().BeFalse();
    }

    [Theory(DisplayName =
        "Any answer other than 202 or a 4xx refusal (a 408 is not one) is unconfirmed, not a refusal, because behind a gateway the write may " +
        "still land, so the item must stay in the revert record.")]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    public async Task client_throws_for_an_unconfirmed_answer(HttpStatusCode status)
    {
        // Arrange
        var sut = CreateClient(new RecordingHandler { Status = status });

        // Act
        var act = async () => await sut.SetLanguage(
            new Uri("https://api.example.test/"), Guid.NewGuid(), Guid.NewGuid(), "sw", CancellationToken.None);

        // Assert
        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }

    private static CuratorEpisodeLanguageClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler), Options.Create(new CuratorOptions { Token = Guid.NewGuid().ToString("N") }));

    [Fact(DisplayName =
        "The curator token is bound from the curator section into its options, and no failure message or printed " +
        "form of the options carries it.")]
    public async Task the_token_is_bound_and_never_printed()
    {
        // Arrange
        var token = Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["curator:token"] = token })
            .Build());
        services.AddEpisodeLanguageRedetectApplyConsoleServices();
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<CuratorOptions>>();
        var sut = new CuratorEpisodeLanguageClient(
            new HttpClient(new RecordingHandler { Status = HttpStatusCode.BadGateway }), options);

        // Act
        var act = async () => await sut.SetLanguage(
            new Uri("https://api.example.test/"), Guid.NewGuid(), Guid.NewGuid(), "sw", CancellationToken.None);

        // Assert
        var failure = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        options.Value.Token.Should().Be(token);
        sut.HasToken.Should().BeTrue();
        failure.ToString().Should().NotContain(token);
        options.Value.ToString().Should().NotContain(token);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.Accepted;
        public HttpMethod? Method { get; private set; }
        public Uri? Url { get; private set; }
        public string? Token { get; private set; }
        public string? Body { get; private set; }
        public string? ResponseBody { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Url = request.RequestUri;
            Token = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(Status);
            if (ResponseBody is not null)
            {
                response.Content = new StringContent(ResponseBody);
            }

            return response;
        }
    }

    [Theory(DisplayName =
        "A write accepted without search being re-indexed is listed and fails the run, because a rerun would skip the " +
        "episode as already set (#2051).")]
    [InlineData("Failure")]
    [InlineData(null)]
    public async Task a_write_that_is_not_reindexed_is_listed(string? indexerState)
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri _, Guid _, Guid id, string? language, CancellationToken _) =>
            {
                _episodes[id].Language = language;
                return Written(indexerState);
            });

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitFailed);
        output.Should().Contain("NOT RE-INDEXED").And.Contain(episode.Id.ToString());
    }

    [Theory(DisplayName =
        "Episodes written but not re-indexed are listed however the run ends, because a rerun skips them: a later " +
        "item's failed request, or cancellation, still prints the list.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task not_reindexed_is_listed_when_the_run_stops(bool cancelled)
    {
        // Arrange
        var first = GivenEpisode();
        var second = GivenEpisode();
        var plan = GivenPlan("sw", first, second);
        GivenBackup(first, second);
        using var source = new CancellationTokenSource();
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), first.Id, It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                first.Language = "sw";
                if (cancelled)
                {
                    source.Cancel();
                }

                return new LanguageWriteResult(true, 202, "Failure");
            });
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), second.Id, It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("unreachable"));
        var output = new StringWriter();
        var request = new LanguageApplyRequest
        {
            Plan = PlanFile, Apply = true, Approval = plan.ApprovalPhrase(), BackupDirectory = Backup
        };
        _mocker.Use(_mocker.CreateInstance<LanguageRedetectClassifier>());
        var sut = _mocker.CreateInstance<LanguageApplyProcessor>();

        // Act
        var run = () => sut.Run(request, output, source.Token);
        if (cancelled)
        {
            await run.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            await run();
        }

        // Assert
        output.ToString().Should().Contain("NOT RE-INDEXED").And.Contain(first.Id.ToString());
    }

    [Fact(DisplayName =
        "A read-back that throws stops the run saying the write is unconfirmed, rather than ending on an unhandled " +
        "error (#2051).")]
    public async Task a_read_back_that_throws_is_reported()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        _mocker.GetMock<ICuratorEpisodeLanguageClient>()
            .Setup(c => c.SetLanguage(It.IsAny<Uri>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                _mocker.GetMock<IEpisodeRepository>()
                    .Setup(r => r.GetEpisode(_podcast.Id, episode.Id))
                    .ThrowsAsync(new InvalidOperationException("throttled"));
                return Written();
            });

        // Act
        var (exit, output) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitFailed);
        output.Should().Contain("STOPPED").And.Contain("unconfirmed");
    }

    [Fact(DisplayName = "The indexer outcome is read from the accepted answer's body (#2051).")]
    public async Task client_reads_the_indexer_state()
    {
        // Arrange
        var sut = CreateClient(new RecordingHandler { ResponseBody = """{"searchIndexerState":"Failure"}""" });

        // Act
        var result = await sut.SetLanguage(
            new Uri("https://api.example.test/"), Guid.NewGuid(), Guid.NewGuid(), "sw", CancellationToken.None);

        // Assert
        result.SearchIndexerState.Should().Be("Failure");
        result.Reindexed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A rerun is checked against the backup only for what it would still write, so a new dump holding the language " +
        "already written does not refuse the whole plan (#2051).")]
    public async Task a_rerun_ignores_the_backup_of_written_items()
    {
        // Arrange
        var written = GivenEpisode();
        var left = GivenEpisode();
        var plan = GivenPlan("sw", written, left);
        written.Language = "sw";
        GivenBackup(written, left);

        // Act
        var (exit, _) = await Apply(plan);

        // Assert
        exit.Should().Be(LanguageApplyProcessor.ExitOk);
        left.Language.Should().Be("sw");
    }

    [Fact(DisplayName =
        "A region a curator added to an applied language is an edit, so a revert leaves the episode alone (#2051).")]
    public async Task a_region_edit_is_not_reverted()
    {
        // Arrange
        var episode = GivenEpisode();
        var plan = GivenPlan("sw", episode);
        GivenBackup(episode);
        await Apply(plan);
        var record = Records("revert").Single();
        episode.Language = "sw-KE";

        // Act
        await Revert(record);

        // Assert
        episode.Language.Should().Be("sw-KE");
    }
}
