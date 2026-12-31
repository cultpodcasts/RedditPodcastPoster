using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Merging;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

/// <summary>
/// #2298 (Jon, 31 Dec 2026): an upload published long after its episode enriches that episode when two strong clues
/// agree (length, episode number, title, description opening). One clue is for a person (RPP#2308) and, until then, is
/// added as a new episode.
/// </summary>
public class LatePublicationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly EpisodeMerger _merger = EpisodeDomainTestServices.CreateMerger();
    private readonly Podcast _podcast;
    private readonly DateTime _original;
    private readonly DateTime _late;
    private readonly TimeSpan _length = TimeSpan.FromMinutes(30);
    private readonly string _title;
    private readonly string _opening;

    public LatePublicationRules()
    {
        _podcast = _fixture.CreatePodcast();
        _original = DomainTestFixture.UtcAtTime(-200, _fixture.CreateNonMidnightTimeOfDay());
        _late = DomainTestFixture.UtcAtTime(-2, _fixture.CreateNonMidnightTimeOfDay());
        _title = _fixture.CreateTitle(8);
        _opening = Sentence();
    }

    [Flags]
    public enum Agrees
    {
        Length = 1,
        Title = 2,
        Opening = 4,
        Number = 8
    }

    [Theory(DisplayName =
        "A late upload enriches the stored episode when two clues agree on it, whichever two they are, however long " +
        "after the episode it was published.")]
    [InlineData(Agrees.Length | Agrees.Title)]
    [InlineData(Agrees.Length | Agrees.Opening)]
    [InlineData(Agrees.Length | Agrees.Number)]
    [InlineData(Agrees.Title | Agrees.Opening)]
    [InlineData(Agrees.Title | Agrees.Number)]
    [InlineData(Agrees.Opening | Agrees.Number)]
    public void two_clues_join(Agrees agrees)
    {
        // Arrange
        var stored = Stored(agrees);
        var upload = Video(agrees);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(stored.Id);
        EpisodeServicePresence.YouTubeEpisodeId(stored).Should()
            .Be(EpisodeServicePresence.YouTubeEpisodeId(upload));
        stored.ReleaseUtc.Should().Be(_original);
    }

    [Fact(DisplayName = "Audio published long after a video-only episode enriches it when two clues agree.")]
    public void late_audio_joins_video()
    {
        // Arrange
        var video = Episode(_fixture.CreateTitle(8), _length, _opening, _original,
            e => EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId()));
        var audio = Episode(_fixture.CreateTitle(8), _length, _opening, _late,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId()));

        // Act
        var result = _merger.MergeEpisodes(_podcast, [video], [audio]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(video.Id);
    }

    [Fact(DisplayName =
        "Several retitled videos uploaded together months after their audio each enrich their own episode, " +
        "so no new episode is added.")]
    public void a_batch_of_late_uploads_enriches_each_episode()
    {
        // Arrange
        var audios = Enumerable.Range(1, 6)
            .Select(i => Audio(_fixture.CreateTitle(8), TimeSpan.FromMinutes(20 + 7 * i), Sentence()))
            .ToList();
        var uploads = audios
            .Select(a => Upload(_fixture.CreateTitle(8), a.Length + TimeSpan.FromSeconds(1), a.Description))
            .ToList();

        // Act
        var result = _merger.MergeEpisodes(_podcast, audios, uploads);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Select(x => (x.Existing.Id, x.NewDetails.Title)).Should()
            .Equal(audios.Zip(uploads, (a, u) => (a.Id, u.Title)));
    }

    [Theory(DisplayName =
        "A late upload with only one clue is added as a new episode, and the matcher reports it for a person to " +
        "decide, naming the candidate episode.")]
    [InlineData(Agrees.Length, LatePublicationClues.Length)]
    [InlineData(Agrees.Title, LatePublicationClues.Title)]
    [InlineData(Agrees.Opening, LatePublicationClues.Opening)]
    [InlineData(Agrees.Number, LatePublicationClues.Number)]
    public void one_clue_is_for_a_person(Agrees agrees, LatePublicationClues clue)
    {
        // Arrange
        var stored = Stored(agrees);
        var upload = Video(agrees);

        // Act
        var decision = new LatePublicationCorpus(_podcast.Name, [stored]).Decide(upload, null);
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        decision.Outcome.Should().Be(LatePublicationOutcome.HoldForPerson);
        decision.Target.Should().BeNull();
        decision.Candidates.Should().ContainSingle().Which.Clues.Should().Be(clue);
        result.AddedEpisodes.Should().ContainSingle();
        result.MergedEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName = "A late upload with no clue is a new episode.")]
    public void no_clue_is_new()
    {
        // Arrange
        var stored = Stored(0);
        var upload = Video(0);

        // Act
        var decision = new LatePublicationCorpus(_podcast.Name, [stored]).Decide(upload, null);

        // Assert
        decision.Outcome.Should().Be(LatePublicationOutcome.New);
        decision.Candidates.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A late upload never joins an episode whose length differs by more than the greater of five minutes and " +
        "ten percent, however many other clues agree.")]
    [InlineData(30, 300, true)]
    [InlineData(30, 301, false)]
    [InlineData(120, 720, true)]
    [InlineData(120, 860, false)]
    public void length_limit(int storedMinutes, int longerBySeconds, bool joins)
    {
        // Arrange
        var length = TimeSpan.FromMinutes(storedMinutes);
        var stored = Audio(_title, length, _opening);
        var upload = Upload(_title, length + TimeSpan.FromSeconds(longerBySeconds), _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.MergedEpisodes.Should().HaveCount(joins ? 1 : 0);
        result.AddedEpisodes.Should().HaveCount(joins ? 0 : 1);
    }

    [Theory(DisplayName =
        "A late upload never joins an episode with a different part, episode or season number, reading [3/6] as " +
        "part three of six.")]
    [InlineData("[3/6] ", "[6/6] ")]
    [InlineData("Episode 3 - ", "Episode 6 - ")]
    [InlineData("S1E3 ", "S2E3 ")]
    [InlineData("Part 1: ", "Part 2: ")]
    [InlineData("S4E9pt1 ", "S4E9pt2 ")]
    [InlineData("S4E9Part1 ", "S4E9Part2 ")]
    [InlineData("pt1: ", "pt2: ")]
    public void different_numbers_never_join(string storedMarker, string uploadMarker)
    {
        // Arrange
        var stored = Audio(storedMarker + _title, _length, _opening);
        var upload = Upload(uploadMarker + _title, _length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.AddedEpisodes.Should().ContainSingle();
        result.MergedEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName = "A bracketed part such as [3/6] counts as the same part number as Part 3.")]
    public void bracketed_part_reads_as_part_number()
    {
        // Arrange
        var stored = Audio($"Part 3: {_title}", _length, _opening);
        var upload = Upload($"[3/6] {_title}", _length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(stored.Id);
    }

    [Fact(DisplayName =
        "Length is not a clue when another episode of the show is within ten seconds too, even one that already " +
        "has its video.")]
    public void length_counts_only_when_unique()
    {
        // Arrange
        var stored = Audio(_fixture.CreateTitle(8), _length, _opening);
        var other = Audio(_fixture.CreateTitle(8), _length + TimeSpan.FromSeconds(10), Sentence());
        EpisodeServicePresence.SetYouTubeIdentity(other, _fixture.CreateYouTubeId());
        var upload = Upload(_fixture.CreateTitle(8), _length, _opening);

        // Act
        var decision = new LatePublicationCorpus(_podcast.Name, [stored, other]).Decide(upload, null);

        // Assert
        decision.Outcome.Should().Be(LatePublicationOutcome.HoldForPerson);
        decision.Candidates.Should().ContainSingle().Which.Clues.Should().Be(LatePublicationClues.Opening);
    }

    [Fact(DisplayName = "A description opening the show repeats across episodes is not a clue.")]
    public void repeated_opening_is_not_a_clue()
    {
        // Arrange
        var stored = Enumerable.Range(1, 3)
            .Select(i => Audio(_fixture.CreateTitle(8), TimeSpan.FromMinutes(20 * i), _opening))
            .ToList();
        var upload = Upload(_fixture.CreateTitle(8), stored[0].Length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, stored, [upload]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When two episodes each have two clues, the late upload joins neither and is for a person to decide.")]
    public void a_tie_joins_neither()
    {
        // Arrange
        var sameLengthAndNumber = Audio($"Episode 4 {_fixture.CreateTitle(8)}", _length, Sentence());
        var sameTitleAndOpening = Audio(_title, _length + TimeSpan.FromMinutes(2), _opening);
        var upload = Upload($"Episode 4 {_title}", _length, _opening);

        // Act
        var decision = new LatePublicationCorpus(_podcast.Name, [sameLengthAndNumber, sameTitleAndOpening])
            .Decide(upload, null);

        // Assert
        decision.Outcome.Should().Be(LatePublicationOutcome.HoldForPerson);
        decision.Target.Should().BeNull();
        decision.Candidates.Should().HaveCount(2);
    }

    [Fact(DisplayName = "A late upload is not offered an episode that already holds a video.")]
    public void episode_with_video_is_not_a_candidate()
    {
        // Arrange
        var stored = Audio(_title, _length, _opening);
        EpisodeServicePresence.SetYouTubeIdentity(stored, _fixture.CreateYouTubeId());
        var upload = Upload(_title, _length, _opening);

        // Act
        var decision = new LatePublicationCorpus(_podcast.Name, [stored]).Decide(upload, null);

        // Assert
        decision.Outcome.Should().Be(LatePublicationOutcome.New);
    }

    [Fact(DisplayName =
        "A TV show or news organisation is not joined on late-publication clues, because only podcasts were measured.")]
    public void catalogue_parents_are_unchanged()
    {
        // Arrange
        _podcast.CatalogueParentSameTitleMatching = true;
        var stored = Audio(_fixture.CreateTitle(8), _length, _opening);
        var upload = Upload(_fixture.CreateTitle(8), _length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "Audio released 30 days or less after a video-only episode is not joined to it on clues, because a week whose " +
        "video has not arrived must not attach to an earlier one; beyond 30 days it is.")]
    [InlineData(30, false)]
    [InlineData(31, true)]
    public void recent_video_only_is_not_joined_by_audio(int daysAfterVideo, bool joins)
    {
        // Arrange
        var video = Episode(_fixture.CreateTitle(8), _length, _opening, _late.AddDays(-daysAfterVideo),
            e => EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId()));
        var audio = Episode(_fixture.CreateTitle(8), _length, _opening, _late,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId()));

        // Act
        var result = _merger.MergeEpisodes(_podcast, [video], [audio]);

        // Assert
        result.MergedEpisodes.Should().HaveCount(joins ? 1 : 0);
        result.AddedEpisodes.Should().HaveCount(joins ? 0 : 1);
    }

    [Fact(DisplayName =
        "A podcast merge preview does not use late-publication clues, which need the show's whole list of episodes.")]
    public void find_match_is_unchanged()
    {
        // Arrange
        var stored = Audio(_fixture.CreateTitle(8), _length, _opening);
        var upload = Upload(_fixture.CreateTitle(8), _length, _opening);

        // Act
        var lookup = _merger.FindMatch(_podcast, upload, [stored]);

        // Assert
        lookup.Match.Should().BeNull();
    }

    [Theory(DisplayName = "A part glued to an episode code is the same part as one written apart.")]
    [InlineData("S4E9pt2 ", "S4E9 Part 2: ")]
    [InlineData("S4E9 pt2 ", "S4E9pt2 ")]
    public void glued_part_reads_as_part_number(string storedMarker, string uploadMarker)
    {
        // Arrange
        var stored = Audio(storedMarker + _title, _length, _opening);
        var upload = Upload(uploadMarker + _title, _length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(stored.Id);
    }

    [Fact(DisplayName = "Running the merge again with the same upload changes nothing.")]
    public void second_run_is_a_no_op()
    {
        // Arrange
        var stored = Audio(_title, _length, _opening);
        var upload = Upload(_title, _length, _opening);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(upload)!;
        _merger.MergeEpisodes(_podcast, [stored], [upload]);
        var again = Episode(_title, _length, _opening, _late,
            e => EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId));

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [again]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        result.MergedEpisodes.Should().BeEmpty();
        result.EpisodesToSave.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When two uploads in one run both point at one episode, the first joins it and the second is added as new, " +
        "because an episode takes one video.")]
    public void two_uploads_competing_for_one_episode()
    {
        // Arrange
        var stored = Audio(_title, _length, _opening);
        var first = Upload(_title, _length, _opening);
        var second = Upload(_title, _length, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [first, second]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.NewDetails.Should().BeSameAs(first);
        result.AddedEpisodes.Should().ContainSingle().Which.Should().BeSameAs(second);
    }

    [Theory(DisplayName =
        "A length that is unknown on either side does not rule an episode out, so two other clues still join.")]
    [InlineData(true)]
    [InlineData(false)]
    public void unknown_length_does_not_rule_out(bool storedUnknown)
    {
        // Arrange
        var stored = Audio(_title, storedUnknown ? TimeSpan.Zero : _length, _opening);
        var upload = Upload(_title, storedUnknown ? _length : TimeSpan.Zero, _opening);

        // Act
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload]);

        // Assert
        result.MergedEpisodes.Should().ContainSingle().Which.Existing.Id.Should().Be(stored.Id);
    }

    [Fact(DisplayName = "An upload the caller holds back is added as new, even when two clues agree.")]
    public void held_back_upload_is_not_joined()
    {
        // Arrange
        var stored = Audio(_title, _length, _opening);
        var upload = Upload(_title, _length, _opening);

        // Act
        var suspects = _merger.FindLatePublicationSuspects(_podcast, [stored], [upload]);
        var result = _merger.MergeEpisodes(_podcast, [stored], [upload], suspects);

        // Assert
        suspects.Should().ContainSingle().Which.Should().BeSameAs(upload);
        result.MergedEpisodes.Should().BeEmpty();
        result.AddedEpisodes.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A TV show or news organisation has no late-publication suspects, so no owner is looked up for its uploads.")]
    public void catalogue_parents_have_no_suspects()
    {
        // Arrange
        _podcast.CatalogueParentSameTitleMatching = true;
        var stored = Audio(_title, _length, _opening);
        var upload = Upload(_title, _length, _opening);

        // Act
        var suspects = _merger.FindLatePublicationSuspects(_podcast, [stored], [upload]);

        // Assert
        suspects.Should().BeEmpty();
    }

    private string Sentence() => _fixture.CreateTitle(12) + ".";

    /// <summary>The stored audio episode an upload built with the same <paramref name="agrees"/> is compared with.</summary>
    private Episode Stored(Agrees agrees) =>
        Audio(
            agrees.HasFlag(Agrees.Number) ? $"Episode 7 {_title}" : _title,
            _length,
            _opening);

    private Episode Video(Agrees agrees)
    {
        var title = agrees.HasFlag(Agrees.Title) ? _title : _fixture.CreateTitle(8);
        return Upload(
            agrees.HasFlag(Agrees.Number) ? $"Episode 7 {title}" : title,
            agrees.HasFlag(Agrees.Length) ? _length : _length + TimeSpan.FromMinutes(3),
            agrees.HasFlag(Agrees.Opening) ? _opening : Sentence());
    }

    private Episode Audio(string title, TimeSpan length, string description) =>
        Episode(title, length, description, _original,
            e => EpisodeServicePresence.SetSpotifyIdentity(e, _fixture.CreateSpotifyId()));

    private Episode Upload(string title, TimeSpan length, string description) =>
        Episode(title, length, description, _late,
            e => EpisodeServicePresence.SetYouTubeIdentity(e, _fixture.CreateYouTubeId()));

    private Episode Episode(
        string title,
        TimeSpan length,
        string description,
        DateTime release,
        Action<Episode> identity) =>
        _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = title;
            e.Length = length;
            e.Description = description;
            e.ReleaseUtc = release;
            identity(e);
        });
}
