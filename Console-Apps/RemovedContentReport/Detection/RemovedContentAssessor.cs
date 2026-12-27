namespace RemovedContentReport.Detection;

/// <summary>
/// The detection rules, pure: signals in, verdicts and evidence out. It reads nothing, writes nothing and never
/// decides an action; a verdict is a candidate for a curator to judge.
/// <list type="bullet">
/// <item>An episode is <see cref="RemovalVerdict.Available"/> when ANY held service (an upload, a Spotify or an
/// Apple id, or a link on another service) still has it, including a YouTube alternate (RPP #1411).</item>
/// <item>An error, or a quota or budget stop, is never a removal: the episode is
/// <see cref="RemovalVerdict.Unknown"/>.</item>
/// <item>It is <see cref="RemovalVerdict.LikelyRemoved"/> only when EVERY held service says gone (a YouTube video
/// not returned, private, deleted or rejected; Spotify or Apple definitely not found).</item>
/// <item>One service gone and the rest unchecked is <see cref="RemovalVerdict.PartiallyUnavailable"/>.</item>
/// <item>A thumbnail that fails is weak evidence: it never creates a verdict, and may only lift confidence.</item>
/// <item>A series with MORE than <see cref="SeriesPatternThresholds.PurgeShare"/> of its conclusive episodes
/// LikelyRemoved (PartiallyUnavailable never counts), with at least <see cref="SeriesPatternThresholds.MinConclusiveEpisodes"/>
/// conclusive and no more Unknown than conclusive episodes, is a
/// publisher purge, which corroborates each candidate.</item>
/// </list>
/// </summary>
public static class RemovedContentAssessor
{
    private const string YouTube = "YouTube";
    private const string Spotify = "Spotify";
    private const string Apple = "Apple";
    private const string Thumbnail = "Thumbnail";

    public static SeriesAssessment Assess(
        IReadOnlyList<EpisodeSignals> episodes,
        SeriesPatternThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        thresholds ??= new SeriesPatternThresholds();

        var assessments = episodes.Select(AssessEpisode).ToList();

        var count = (RemovalVerdict verdict) => assessments.Count(a => a.Verdict == verdict);
        var conclusive = assessments.Count(a => a.Verdict != RemovalVerdict.Unknown);
        var removed = count(RemovalVerdict.LikelyRemoved);
        var unknown = count(RemovalVerdict.Unknown);
        var enoughToJudge = conclusive >= thresholds.MinConclusiveEpisodes && unknown <= conclusive;
        var isPurge = enoughToJudge && (double)removed / conclusive > thresholds.PurgeShare;

        if (isPurge)
        {
            for (var i = 0; i < assessments.Count; i++)
            {
                assessments[i] = CorroborateWithPattern(assessments[i], removed, conclusive);
            }
        }

        return new SeriesAssessment(
            assessments,
            count(RemovalVerdict.Available),
            count(RemovalVerdict.LikelyRemoved),
            count(RemovalVerdict.PartiallyUnavailable),
            count(RemovalVerdict.Unknown),
            isPurge,
            IsInconclusive: assessments.Count > 0 && !enoughToJudge);
    }

    private static EpisodeAssessment CorroborateWithPattern(EpisodeAssessment assessment, int removed, int conclusive)
    {
        if (assessment.Verdict != RemovalVerdict.LikelyRemoved)
        {
            return assessment;
        }

        return assessment with
        {
            Confidence = RemovalConfidence.High,
            Evidence = assessment.Evidence
                .Append(new Evidence(
                    EvidenceStrength.Info,
                    "Series",
                    $"publisher-purge pattern: {removed} of {conclusive} conclusive episodes are gone from every held service"))
                .ToArray()
        };
    }

    private static EpisodeAssessment AssessEpisode(EpisodeSignals episode)
    {
        var evidence = new List<Evidence>();
        var youTube = AggregateYouTube(episode.YouTube, evidence);
        AddServiceEvidence(Spotify, episode.Spotify, evidence);
        AddServiceEvidence(Apple, episode.Apple, evidence);

        var others = episode.OtherServices ?? [];
        foreach (var other in others)
        {
            AddServiceEvidence(other, ServiceState.NotChecked, evidence);
        }

        var held = new[]
            {
                (Name: YouTube, State: youTube),
                (Name: Spotify, State: episode.Spotify),
                (Name: Apple, State: episode.Apple)
            }
            .Concat(others.Select(name => (Name: name, State: ServiceState.NotChecked)))
            .Where(s => s.State != ServiceState.NoId)
            .ToArray();

        var thumbnailUnusable = episode.Thumbnail == ThumbnailState.Unusable;
        if (thumbnailUnusable)
        {
            evidence.Add(new Evidence(
                EvidenceStrength.Weak,
                Thumbnail,
                "stored YouTube thumbnail no longer serves an image (weak: a wrong thumbnail URL looks the same)"));
        }

        if (held.Length == 0)
        {
            evidence.Add(new Evidence(EvidenceStrength.Info, "Episode", "holds no YouTube, Spotify, Apple or other service link to check"));
            return Result(episode, RemovalVerdict.Unknown, RemovalConfidence.None, evidence);
        }

        if (held.Any(s => s.State == ServiceState.Present))
        {
            return Result(episode, RemovalVerdict.Available, RemovalConfidence.High, evidence);
        }

        if (held.Any(s => s.State == ServiceState.Error))
        {
            evidence.Add(new Evidence(
                EvidenceStrength.Info, "Episode", "a check failed, so the episode is not judged (never a removal on error)"));
            return Result(episode, RemovalVerdict.Unknown, RemovalConfidence.None, evidence);
        }

        var missing = held.Where(s => s.State == ServiceState.Missing).ToArray();
        if (missing.Length == 0)
        {
            return Result(episode, RemovalVerdict.Unknown, RemovalConfidence.None, evidence);
        }

        if (missing.Length < held.Length)
        {
            var unchecked_ = string.Join(", ", held.Where(s => s.State == ServiceState.NotChecked).Select(s => s.Name));
            evidence.Add(new Evidence(
                EvidenceStrength.Info, "Episode", $"{unchecked_} not checked, so it may still play there"));
            return Result(episode, RemovalVerdict.PartiallyUnavailable, RemovalConfidence.Medium, evidence);
        }

        var explicitYouTube = episode.YouTube.Any(u =>
            u.State is YouTubeUploadState.Deleted or YouTubeUploadState.Rejected);
        var confidence = explicitYouTube || missing.Length >= 2 || thumbnailUnusable
            ? RemovalConfidence.High
            : RemovalConfidence.Medium;
        return Result(episode, RemovalVerdict.LikelyRemoved, confidence, evidence);
    }

    private static EpisodeAssessment Result(
        EpisodeSignals episode,
        RemovalVerdict verdict,
        RemovalConfidence confidence,
        List<Evidence> evidence) =>
        new(episode, verdict, confidence, evidence);

    /// <summary>One state for the episode's YouTube side: present when ANY upload is, else gone only when all are.</summary>
    private static ServiceState AggregateYouTube(IReadOnlyList<YouTubeUploadSignal> uploads, List<Evidence> evidence)
    {
        if (uploads.Count == 0)
        {
            return ServiceState.NoId;
        }

        foreach (var upload in uploads)
        {
            evidence.Add(DescribeUpload(upload));
        }

        if (uploads.Any(u => u.State == YouTubeUploadState.Available))
        {
            return ServiceState.Present;
        }

        if (uploads.Any(u => u.State == YouTubeUploadState.Error))
        {
            return ServiceState.Error;
        }

        if (uploads.Any(u => u.State == YouTubeUploadState.NotChecked))
        {
            return ServiceState.NotChecked;
        }

        return ServiceState.Missing;
    }

    private static Evidence DescribeUpload(YouTubeUploadSignal upload) => upload.State switch
    {
        YouTubeUploadState.Available =>
            new Evidence(EvidenceStrength.Info, YouTube, $"video {upload.VideoId} is available"),
        YouTubeUploadState.Private =>
            new Evidence(EvidenceStrength.Strong, YouTube,
                $"video {upload.VideoId} is private (may return if the publisher re-lists it)"),
        YouTubeUploadState.Deleted =>
            new Evidence(EvidenceStrength.Strong, YouTube, $"video {upload.VideoId} is deleted ({upload.Detail})"),
        YouTubeUploadState.Rejected =>
            new Evidence(EvidenceStrength.Strong, YouTube, $"video {upload.VideoId} was rejected ({upload.Detail})"),
        YouTubeUploadState.NotReturned =>
            new Evidence(EvidenceStrength.Strong, YouTube,
                $"video {upload.VideoId} was not returned by videos.list (deleted, private or its channel terminated; " +
                "the API gives no reason to an API key)"),
        YouTubeUploadState.NotChecked =>
            new Evidence(EvidenceStrength.Info, YouTube, $"video {upload.VideoId} was not checked (quota budget reached)"),
        _ =>
            new Evidence(EvidenceStrength.Info, YouTube,
                $"video {upload.VideoId} check failed ({upload.Detail ?? "error"}); says nothing about the video")
    };

    private static void AddServiceEvidence(string service, ServiceState state, List<Evidence> evidence)
    {
        switch (state)
        {
            case ServiceState.Present:
                evidence.Add(new Evidence(EvidenceStrength.Info, service, "lookup found the item"));
                break;
            case ServiceState.Missing:
                evidence.Add(new Evidence(EvidenceStrength.Strong, service, "lookup said not found"));
                break;
            case ServiceState.NotChecked:
                evidence.Add(new Evidence(EvidenceStrength.Info, service, "not checked"));
                break;
            case ServiceState.Error:
                evidence.Add(new Evidence(EvidenceStrength.Info, service,
                    "lookup errored or was rate limited; says nothing about the item"));
                break;
        }
    }
}
