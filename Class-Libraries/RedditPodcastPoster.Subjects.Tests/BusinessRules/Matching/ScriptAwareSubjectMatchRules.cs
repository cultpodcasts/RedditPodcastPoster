using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Subjects.Services;
using RedditPodcastPoster.Text.Sanitisers;

namespace RedditPodcastPoster.Subjects.Tests.BusinessRules.Matching;

/// <summary>
/// #2123 (slice of #2006, Jon, 23 Dec 2026): subject terms written without spaces between words are matched inside
/// running text; English matching is unchanged.
/// </summary>
public class ScriptAwareSubjectMatchRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private Subject _subject = null!;

    public ScriptAwareSubjectMatchRules()
    {
        _mocker.GetMock<ISubjectsProvider>().Setup(x => x.GetAll())
            .Returns(() => new[] { _subject }.ToAsyncEnumerable());
        _mocker.GetMock<ITextSanitiser>()
            .Setup(x => x.ExtractDescription(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string description, string _, string _, string _) => description);
    }

    private async Task<int> Count(string term, string title, string description = "")
    {
        _subject = new Subject(_fixture.Create<string>()) { Aliases = [term] };
        var episode = new Episode { Title = title, Description = description };
        var matches = await _mocker.CreateInstance<SubjectService>().Match(episode);
        return matches.SelectMany(x => x.MatchResults).Sum(x => x.Matches);
    }

    [Theory(DisplayName =
        "A term in a script written without spaces matches inside running text: Japanese kanji and kana, Chinese, " +
        "Thai, Lao, Khmer and Burmese.")]
    [InlineData("オウム真理教", "VOL,1オウム真理教の闇")]
    [InlineData("ローズオブワールド", "ロシアの自己啓発カルトローズオブワールドとは")]
    [InlineData("しんてんち", "韓国のしんてんち教会")]
    [InlineData("法轮功", "揭秘法轮功的真相")]
    [InlineData("ธรรมกาย", "เปิดโปงวัดธรรมกายปทุม")]
    [InlineData("ທຳມະກາຍ", "ວັດທຳມະກາຍໃໝ່")]
    [InlineData("ធម្មកាយ", "វត្តធម្មកាយថ្មី")]
    [InlineData("ဓမ္မကာယ", "ဝတ်ဓမ္မကာယအသစ်")]
    [InlineData("\U00020BB7\u7530\u6559", "\u3053\u308C\u306F\U00020BB7\u7530\u6559\u306E\u8A71")]
    public async Task term_without_spaces_matches_inside_running_text(string term, string title)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(1);
    }

    [Fact(DisplayName = "A term written without spaces also matches inside the description.")]
    public async Task term_matches_inside_description()
    {
        // Arrange
        // Act
        var count = await Count("統一教会", _fixture.Create<string>(), "今回は統一教会の話です");

        // Assert
        count.Should().Be(1);
    }

    [Theory(DisplayName =
        "Full-width and half-width forms match their usual forms, whichever side they are on.")]
    [InlineData("NXIVM", "ＶＯＬ，５６０　ＮＸＩＶＭの闇")]
    [InlineData("オウム", "ｵｳﾑ事件")]
    [InlineData("ＮＸＩＶＭ", "Inside NXIVM")]
    public async Task width_forms_are_folded(string term, string title)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(1);
    }

    [Theory(DisplayName =
        "A Latin term next to Japanese, Chinese or Thai text matches, because such text puts no space around it.")]
    [InlineData("NXIVM", "これがNXIVMの闇")]
    [InlineData("NXIVM", "揭秘NXIVM组织")]
    [InlineData("NXIVM", "ลัทธิNXIVMคืออะไร")]
    [InlineData("Aum真理教", "元Aum真理教の信者")]
    public async Task latin_term_beside_unspaced_text_matches(string term, string title)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(1);
    }

    [Theory(DisplayName =
        "A Latin term still does not match inside a longer Latin word or number, in English or in Japanese text.")]
    [InlineData("cult", "A history of culture")]
    [InlineData("cult", "これはcultureの話")]
    [InlineData("cult", "これはoccultの話")]
    [InlineData("Aum真理教", "Xaum真理教")]
    [InlineData("MOVE", "これはＲＥＭＯＶＥの話")]
    public async Task latin_boundaries_are_kept(string term, string title)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(0);
    }

    [Theory(DisplayName = "English matching is unchanged: whole words only, without regard to case.")]
    [InlineData("Scientology", "Leaving SCIENTOLOGY: a story", 1)]
    [InlineData("Scientology", "Scientologys", 0)]
    [InlineData("The Family", "Inside The Family™ today", 1)]
    [InlineData("The Family", "\U0001F642 Inside The Family™｜today", 1)]
    public async Task english_matching_is_unchanged(string term, string title, int expected)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(expected);
    }

    [Theory(DisplayName =
        "Only full-width and half-width characters are folded: a symbol such as the trade mark or a superscript " +
        "beside a Latin term does not become part of the word, even with kana in the same text.")]
    [InlineData("Scientology", "Scientology™ today ツ")]
    [InlineData("Scientology", "Scientology™の闇")]
    [InlineData("NXIVM", "NXIVM¹ ・ ＶＯＬ５")]
    [InlineData("オウム", "ｵｳﾑ™事件")]
    public async Task symbols_are_not_folded(string term, string title)
    {
        // Arrange
        // Act
        var count = await Count(term, title);

        // Assert
        count.Should().Be(1);
    }

    [Fact(DisplayName = "A half-width kana voiced mark folds together with its letter.")]
    public async Task half_width_voiced_kana_matches()
    {
        // Arrange
        // Act
        var count = await Count("グル", "ｸﾞﾙの話");

        // Assert
        count.Should().Be(1);
    }

    [Fact(DisplayName = "Text with a broken character pair is still matched rather than failing the episode.")]
    public async Task invalid_unicode_does_not_fail()
    {
        // Arrange
        var title = "オウム真理教の闇" + '\ud800';

        // Act
        var count = await Count("オウム真理教", title);

        // Assert
        count.Should().Be(1);
    }
}
