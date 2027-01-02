namespace LatePublicationReplay;

public enum Late
{
    Video,
    Audio
}

/// <summary>One upload replayed against its show. <see cref="Expected"/> null means "must be a new episode".</summary>
public sealed record Case(
    string Ticket,
    string Label,
    string Data,
    Ep? Incoming,
    IReadOnlyList<Ep> Stored,
    string? Expected,
    Late Direction);

/// <summary>Past incidents, from the tickets, the backup, public search and Apple's public lookup.</summary>
public static class Incidents
{
    public static async Task<List<Case>> Build(IReadOnlyList<(string PodcastId, Ep Ep)> backup, Public web)
    {
        var cases = new List<Case>();

        async Task<List<Ep>> Show(string name)
        {
            var records = backup.Where(x => x.Ep.Show == name).Select(x => x.Ep).ToDictionary(x => x.Id);
            var live = await web.Search(name);

            // A record the backup holds but search no longer lists has since been deleted (often the very duplicate
            // the incident created). Removed records are never listed, so they are kept.
            foreach (var gone in records.Values.Where(x => !x.Removed && live.All(y => y.Id != x.Id)).ToList())
            {
                records.Remove(gone.Id);
            }

            foreach (var found in live)
            {
                records[found.Id] = records.TryGetValue(found.Id, out var old)
                    ? found with { AppleShowId = old.AppleShowId, AppleEpisodeId = old.AppleEpisodeId }
                    : found;
            }

            return records.Values.ToList();
        }

        async Task<Ep?> FromApple(List<Ep> show, string title, string name)
        {
            var id = show.Select(x => x.AppleShowId).FirstOrDefault(x => x != null);
            return id == null
                ? null
                : (await web.Apple(id.Value, name))
                .FirstOrDefault(x => Rules.Normalise(x.Title) == Rules.Normalise(title));
        }

        // The stored record as it was before the incoming platform was ever attached to it.
        static Ep Before(Ep ep, Late direction) => direction == Late.Video
            ? ep with { YouTube = false, YouTubeId = null }
            : ep with { Spotify = false, Apple = false };

        void Add(string ticket, string label, string data, Ep? incoming, IEnumerable<Ep> show, string? target,
            Late direction, params string[] exclude)
        {
            var stored = show
                .Where(x => !exclude.Contains(x.Id) && x.Id != incoming?.Id)
                .Select(x => x.Id == target ? Before(x, direction) : x)
                .ToList();
            var missing = incoming == null || (target != null && stored.All(x => x.Id != target));
            cases.Add(new Case(ticket, label, missing ? "NOT REPLAYABLE: " + data : data,
                missing ? null : incoming, stored, target, direction));
        }

        static Ep Fixture(string id, string show, string title, int seconds, Late direction, string description = "") =>
            new(id, show, title, description, seconds, direction == Late.Video, direction == Late.Audio,
                false);

        string? Id(IEnumerable<Ep> show, string prefix) => show.FirstOrDefault(x => x.Id.StartsWith(prefix))?.Id;

        var cape = await Show("The Cult on the Cape");
        var capeTarget = "7dfa08d7-f421-4336-8ff7-cfef707fdd8b";
        var capeVideo = cape.FirstOrDefault(x => x.Id == "a2384d4b-4957-4531-a3d5-c3cc0a098ea2");
        var capeData = capeVideo != null ? "stored records for both sides" : "incoming from the ticket (no description)";
        capeVideo ??= Fixture("in-1806", "The Cult on the Cape",
            "The Cult on the Cape | Episode 44 - Stories from the Stand", 1958, Late.Video);
        Add("#1806", "Episode 44 video, 82 days late", capeData, capeVideo with { Spotify = false, Apple = false },
            cape, capeTarget, Late.Video, capeVideo.Id);

        var dive = await Show("The Deep Dive Project");
        const string diveTitle =
            "Celebrity exorcist who gave BAD medical \"advice\" PUBLICLY SILENCED by bishop for ONE YEAR (pt.II)";
        var diveAudio = await FromApple(dive, diveTitle, "The Deep Dive Project");
        Add("#1445", "Spotify pt.II with edited title",
            diveAudio != null ? "audio text from Apple lookup, length from the ticket" : "audio title and length from the ticket; no audio description",
            diveAudio is { } found1445 ? found1445 with { Seconds = 5620 } : Fixture("in-1445", "The Deep Dive Project", diveTitle, 5620, Late.Audio),
            dive, Id(dive, "dc7488e3"), Late.Audio);

        var teller = await Show("The Storyteller: Narcissist's Playbook");
        var tellerVideo = teller.FirstOrDefault(x => x.YouTubeId == "K4Rh-ill784");
        var tellerTarget = Id(teller, "a079aa90");
        var tellerData = tellerVideo != null && tellerVideo.Id != tellerTarget
            ? "stored video record"
            : "video title and length from the ticket; no video description";
        var tellerIncoming = tellerVideo != null && tellerVideo.Id != tellerTarget
            ? tellerVideo with { Spotify = false, Apple = false }
            : Fixture("in-1675", "The Storyteller: Narcissist's Playbook",
                "EP 6 - The Storyteller: Narcissist's Playbook (Sam Vaknin Exposed) by Isla Traquair", 3409, Late.Video);
        Add("#1675", "EP 6 video must not go to EP 41", tellerData, tellerIncoming, teller, tellerTarget, Late.Video,
            tellerIncoming.Id);

        Add("#1837", "EP 6 Part 2 against stored EP 6 Part 1", "synthetic (the ticket is a unit rule)",
            Fixture("in-1837", "Synthetic", "The long story EP 6 Part 2", 3600, Late.Video),
            [Fixture("a", "Synthetic", "The long story EP 6 Part 1", 3600, Late.Audio)], null, Late.Video);

        Add("#2301", "[3/6] against stored [6/6]", "synthetic, equal title stem and length",
            Fixture("in-bracket", "Synthetic", "[3/6] The long story of the island", 1803, Late.Video),
            [Fixture("b", "Synthetic", "[6/6] The long story of the island", 1803, Late.Audio)], null, Late.Video);

        var carney = await Show("Scott Carney Investigates");
        const string carneyTitle = "The brainwashing cult of Joe Dispenza";
        var carneyAudio = await FromApple(carney, carneyTitle, "Scott Carney Investigates");
        Add("#1888", "Spotify re-publication 2.4 years after the video",
            carneyAudio != null ? "audio text from Apple lookup, Spotify length from the ticket" : "audio title and length from the ticket; no audio description",
            carneyAudio is { } found1888 ? found1888 with { Seconds = 1506 } : Fixture("in-1888", "Scott Carney Investigates", carneyTitle, 1506, Late.Audio),
            carney, carney.FirstOrDefault(x => x.YouTubeId == "cc47pOGXleQ")?.Id, Late.Audio);

        var weekly = Enumerable.Range(1, 6)
            .Select(i => new Ep($"w{i}", "Synthetic", "The weekly round table discussion", "", 2700, true,
                i != 1, false))
            .ToList();
        Add("#2107", "this week's audio, this week's video missing", "synthetic, as the failing rule (equal title and length)",
            Fixture("in-2107", "Synthetic", "The weekly round table discussion", 2700, Late.Audio),
            weekly, null, Late.Audio);

        var briefing = await Show("Background Briefing");
        var briefingVideo = briefing.FirstOrDefault(x => x.YouTubeId == "WQiwXEdW6xU");
        var briefingData = briefingVideo != null && briefingVideo.Id != Id(briefing, "d07bdba1")
            ? "public search"
            : "video title and length from the ticket; no video description";
        var briefingIncoming = briefingData == "public search"
            ? briefingVideo! with { Spotify = false, Apple = false }
            : Fixture("in-2202", "Background Briefing",
                "The Unbreakable Cult Episode Two | The recruiter | Background Briefing investigation", 2015,
                Late.Video);
        Add("#2202", "\"Episode Two\" video against \"02 ...\" audio", briefingData, briefingIncoming,
            briefing, Id(briefing, "d07bdba1"), Late.Video, briefingIncoming.Id);

        const string cultName = "This COULD Be A Cult";
        var cult = await Show(cultName);
        var uploads = cult
            .Where(x => x.YouTube && !x.Audio && x.Release >= new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc))
            .ToList();
        var uploadIds = uploads.Select(x => x.Id).ToArray();
        // The six known pairs: start of the uploaded title, then words found only in the June audio title.
        (string Upload, string Audio)[] pairs =
        [
            ("Engagement Ring", "Engagement Ring: Diamond"), ("Attachment Styles", "Attachment Style Spiral"),
            ("Fitness Bike", "The Fitness Bike (The"), ("Parasocial", "You Are the Product (The Parasocial"),
            ("Biohacking", "Biohacking Sermon"), ("The Healing Boyfriend", "The Healing Boyfriend (The Wound")
        ];
        foreach (var upload in uploads.OrderBy(x => x.Title, StringComparer.Ordinal))
        {
            var pair = pairs.FirstOrDefault(p => upload.Title.StartsWith(p.Upload, StringComparison.Ordinal));
            var target = pair.Audio == null
                ? null
                : cult.FirstOrDefault(x => !uploadIds.Contains(x.Id) && x.Title.Contains(pair.Audio))?.Id;
            var rest = cult.Where(x => !uploadIds.Contains(x.Id));
            Add("#2298", upload.Title, "public search",
                pair.Audio != null && target == null ? null : upload, rest, target, Late.Video);
        }

        return cases;
    }
}
