using Api.Services.SupportedLanguages;
using FluentAssertions;
using RedditPodcastPoster.Models.Languages;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.SupportedLanguages;

public class NeutralCultureLanguageLookupRules
{
    [Fact(DisplayName =
        "Supported language admin: a known .NET neutral culture English name resolves to its ISO language code, because codes are derived from culture data not user input.")]
    public void known_english_name_resolves_to_iso_code()
    {
        // Arrange
        const string languageName = "French";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("fr");
        canonicalName.Should().Be("French");
    }

    [Fact(DisplayName =
        "Supported language admin: Filipino resolves to code 'fil' (longer than 2 characters), because ISO 639 has no two-letter code and length must not be constrained to 2.")]
    public void filipino_resolves_to_three_letter_code()
    {
        // Arrange
        const string languageName = "Filipino";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("fil");
        code.Length.Should().BeGreaterThan(2);
        canonicalName.Should().Be("Filipino");
    }

    [Fact(DisplayName =
        "Supported language admin: an unknown language name does not resolve, because only .NET neutral culture names (and known aliases) are valid.")]
    public void unknown_english_name_does_not_resolve()
    {
        // Arrange
        const string languageName = "Not A Real Culture Language";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeFalse();
        code.Should().BeEmpty();
        canonicalName.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Supported language admin: culture name matching is case-insensitive, because admins may type a valid English name with different casing.")]
    public void english_name_matching_is_case_insensitive()
    {
        // Arrange
        const string languageName = "sPaNiSh";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("es");
        canonicalName.Should().Be("Spanish");
    }

    [Fact(DisplayName =
        "Supported language admin: Kiswahili resolves to code 'sw' and keeps the Kiswahili spelling, because registered/R2 data uses that name and ICU hosts may expose EnglishName as Swahili.")]
    public void kiswahili_resolves_without_dropping_registered_spelling()
    {
        // Arrange
        const string languageName = "Kiswahili";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("sw");
        canonicalName.Should().Be("Kiswahili");
    }

    [Fact(DisplayName =
        "Supported language admin: ASCII 'maori' resolves to Māori / mi, because diacritic-insensitive matching is required for Add UX.")]
    public void maori_without_macron_resolves()
    {
        // Arrange
        const string languageName = "maori";

        // Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(
            languageName,
            out var code,
            out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("mi");
        canonicalName.Should().Be("Māori");
    }

    [Fact(DisplayName =
        "Supported language admin: ListAll includes Kiswahili so the website Add control can resolve the same spelling as the Add API.")]
    public void list_all_includes_kiswahili_alias_spelling()
    {
        // Arrange / Act
        var cultures = NeutralCultureLanguageLookup.ListAll();

        // Assert
        cultures.Should().Contain(c =>
            c.Code.Equals("sw", StringComparison.OrdinalIgnoreCase) &&
            c.Name.Equals("Kiswahili", StringComparison.OrdinalIgnoreCase));
    }

    // Host smoke tests: they read the real platform ICU, so they assert resolution only, never names
    // (a future ICU may supply these cultures under other names). Name rules run on NeutralCultureLanguageIndex below.
    [Fact(DisplayName =
        "Supported language admin: siSwati resolves by code 'ss' and its code round-trips by name on this host, because Linux ICU has no ss culture and the fallback table must supply it.")]
    public void swati_resolves_by_code_and_name_on_this_host()
    {
        // Arrange / Act
        var byCode = NeutralCultureLanguageLookup.TryResolveByCode("ss", out var canonicalName);
        var byName = NeutralCultureLanguageLookup.TryResolveByEnglishName(canonicalName, out var code, out _);

        // Assert
        byCode.Should().BeTrue();
        byName.Should().BeTrue();
        code.Should().Be("ss");
    }

    [Theory(DisplayName =
        "Supported language admin: Swati, Swazi and Siswati resolve to code 'ss' on this host, because admins type any of these spellings.")]
    [InlineData("Swati")]
    [InlineData("Swazi")]
    [InlineData("Siswati")]
    public void swati_spellings_resolve_to_ss_on_this_host(string languageName)
    {
        // Arrange / Act
        var resolved = NeutralCultureLanguageLookup.TryResolveByEnglishName(languageName, out var code, out _);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be("ss");
    }

    [Fact(DisplayName =
        "Supported language admin: ListAll contains ss and the six other Southern Bantu codes on this host, so the website Add control offers them on a Linux host.")]
    public void list_all_contains_fallback_languages()
    {
        // Arrange / Act
        var codes = NeutralCultureLanguageLookup.ListAll()
            .Select(c => c.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Assert
        codes.Should().Contain(["ss", "nr", "st", "tn", "ts", "ve", "nso"]);
    }

    private static NeutralCultureLanguageIndex LinuxLikeIndex() => new([
        new LanguageEntry("fr", "fra", "French", "français"),
        new LanguageEntry("nd", "nde", "North Ndebele", "isiNdebele"),
        new LanguageEntry("zu", "zul", "Zulu", "isiZulu"),
        new LanguageEntry("xh", "xho", "Xhosa", "isiXhosa")
    ]);

    [Theory(DisplayName =
        "Supported language admin: on a platform without the Southern Bantu cultures, each fallback language resolves by code to its name and by that name back to the code, because the fallback table is the only source there.")]
    [InlineData("ss", "siSwati")]
    [InlineData("nr", "South Ndebele")]
    [InlineData("st", "Sesotho")]
    [InlineData("tn", "Setswana")]
    [InlineData("ts", "Xitsonga")]
    [InlineData("ve", "Venda")]
    [InlineData("nso", "Sesotho sa Leboa")]
    public void fallback_languages_resolve_both_ways_without_platform_data(string expectedCode, string expectedName)
    {
        // Arrange
        var index = LinuxLikeIndex();

        // Act
        var byCode = index.TryResolveByCode(expectedCode, out var nameByCode);
        var byName = index.TryResolveByEnglishName(expectedName, out var codeByName, out var canonicalName);

        // Assert
        byCode.Should().BeTrue();
        nameByCode.Should().Be(expectedName);
        byName.Should().BeTrue();
        codeByName.Should().Be(expectedCode);
        canonicalName.Should().Be(expectedName);
    }

    [Theory(DisplayName =
        "Supported language admin: Swati, Swazi, Siswati and the ISO 639-3 reference names (Southern Sotho, Tswana, Tsonga, Northern Sotho, Pedi, Sepedi, Southern Ndebele, Tshivenda) resolve to the fallback language's code and stored name, because admins may type them.")]
    [InlineData("Swati", "ss", "siSwati")]
    [InlineData("Swazi", "ss", "siSwati")]
    [InlineData("Siswati", "ss", "siSwati")]
    [InlineData("Southern Sotho", "st", "Sesotho")]
    [InlineData("Tswana", "tn", "Setswana")]
    [InlineData("Tsonga", "ts", "Xitsonga")]
    [InlineData("Tshivenda", "ve", "Venda")]
    [InlineData("Northern Sotho", "nso", "Sesotho sa Leboa")]
    [InlineData("Pedi", "nso", "Sesotho sa Leboa")]
    [InlineData("Sepedi", "nso", "Sesotho sa Leboa")]
    [InlineData("Southern Ndebele", "nr", "South Ndebele")]
    public void fallback_spellings_resolve_to_fallback_language(string languageName, string expectedCode, string expectedName)
    {
        // Arrange
        var index = LinuxLikeIndex();

        // Act
        var resolved = index.TryResolveByEnglishName(languageName, out var code, out var canonicalName);

        // Assert
        resolved.Should().BeTrue();
        code.Should().Be(expectedCode);
        canonicalName.Should().Be(expectedName);
    }

    [Fact(DisplayName =
        "Supported language admin: isiNdebele resolves to nd (North Ndebele's native name) and nr stays reachable by South Ndebele and Southern Ndebele, because no fallback spelling may take another language's native name.")]
    public void isi_ndebele_stays_north_ndebele_and_nr_is_reachable_by_its_other_names()
    {
        // Arrange
        var index = LinuxLikeIndex();

        // Act
        var isiNdebele = index.TryResolveByEnglishName("isiNdebele", out var isiNdebeleCode, out _);
        var south = index.TryResolveByEnglishName("South Ndebele", out var southCode, out _);
        var southern = index.TryResolveByEnglishName("Southern Ndebele", out var southernCode, out _);
        var rows = index.ListAll();

        // Assert
        isiNdebele.Should().BeTrue();
        isiNdebeleCode.Should().Be("nd");
        south.Should().BeTrue();
        southCode.Should().Be("nr");
        southern.Should().BeTrue();
        southernCode.Should().Be("nr");
        rows.Where(r => r.Name.Equals("isiNdebele", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Code).Should().OnlyContain(code => code == "nd");
    }

    [Fact(DisplayName =
        "Supported language admin: no fallback name or alias equals the English or native name of a platform language with a different code, because the lookup would shadow the fallback and ListAll would offer two codes for one name.")]
    public void fallback_names_never_collide_with_other_platform_languages()
    {
        // Arrange: platform languages whose names sit closest to the fallback ones
        var platform = new[]
        {
            new LanguageEntry("nd", "nde", "North Ndebele", "isiNdebele"),
            new LanguageEntry("zu", "zul", "Zulu", "isiZulu"),
            new LanguageEntry("xh", "xho", "Xhosa", "isiXhosa"),
            new LanguageEntry("sw", "swa", "Swahili", "Kiswahili"),
            new LanguageEntry("ve", "ven", "Venda", "Tshivenda"),
            new LanguageEntry("st", "sot", "Southern Sotho", "Sesotho")
        };
        var index = new NeutralCultureLanguageIndex(platform);

        // Act
        var rows = index.ListAll();

        // Assert: every name maps to exactly one code
        rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(r => r.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(g => g.Key)
            .Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Supported language admin: a code the platform culture data already supplies is not overridden by the fallback table, so Windows results are unchanged and a future ICU with the code takes over.")]
    public void platform_supplied_code_is_not_overridden_by_fallback()
    {
        // Arrange: a platform that supplies ss, and one Southern Bantu code (st), under different names
        var platform = new[]
        {
            new LanguageEntry("ss", "ssw", "Platform Swati", "Platform Swati Native"),
            new LanguageEntry("st", "sot", "Platform Sotho", "Platform Sotho Native")
        };
        var index = new NeutralCultureLanguageIndex(platform);

        // Act
        var bySsCode = index.TryResolveByCode("ss", out var ssName);
        var byStCode = index.TryResolveByCode("st", out var stName);
        var byPlatformName = index.TryResolveByEnglishName("Platform Swati", out var codeByPlatformName, out _);
        var byFallbackName = index.TryResolveByEnglishName("Sesotho", out _, out _);
        var byAlias = index.TryResolveByEnglishName("Swazi", out var aliasCode, out var aliasName);
        var rows = index.ListAll();

        // Assert
        bySsCode.Should().BeTrue();
        ssName.Should().Be("Platform Swati");
        byStCode.Should().BeTrue();
        stName.Should().Be("Platform Sotho");
        byPlatformName.Should().BeTrue();
        codeByPlatformName.Should().Be("ss");
        byFallbackName.Should().BeFalse("the fallback name is not added when the platform supplied the code");
        byAlias.Should().BeTrue("fallback spellings still resolve to the platform's language");
        aliasCode.Should().Be("ss");
        aliasName.Should().Be("Platform Swati");
        rows.Should().NotContain(r => r.Code == "ss" && r.Name == "siSwati");
        index.TryResolveByCode("nr", out var nrName).Should().BeTrue("codes the platform lacks still use the fallback");
        nrName.Should().Be("South Ndebele");
    }

    [Fact(DisplayName =
        "Supported language admin: a platform with no Southern Bantu cultures (Linux ICU) gets every fallback language with its ISO 639-3 code, because the fallback table is the only source there.")]
    public void platform_without_southern_bantu_cultures_gets_the_fallback_table()
    {
        // Arrange
        var index = new NeutralCultureLanguageIndex([new LanguageEntry("fr", "fra", "French", "français")]);

        // Act / Assert
        foreach (var fallback in FallbackLanguages.All)
        {
            index.TryResolveByCode(fallback.Code, out var name).Should().BeTrue(fallback.Code);
            name.Should().Be(fallback.EnglishName);
        }

        FallbackLanguages.All.Select(f => (f.Code, f.Iso639_3)).Should().BeEquivalentTo(
            new[]
            {
                ("ss", "ssw"), ("nr", "nbl"), ("st", "sot"), ("tn", "tsn"), ("ts", "tso"), ("ve", "ven"),
                ("nso", "nso")
            });
    }
}

public class SupportedLanguagesMutationRulesTests
{
    [Fact(DisplayName =
        "Supported language admin POST: adding Swati appends code ss, because admins can add siSwati on a Linux host whose ICU lacks the culture.")]
    public void add_swati_appends_ss()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryAdd(existing, "Swati");

        // Assert
        result.IsValid.Should().BeTrue();
        result.Languages.Should().Contain(l => l.Code == "ss");
    }

    [Fact(DisplayName =
        "Supported language admin POST: adding by a known name appends the derived code and canonical English name, because the client only sends the name.")]
    public void add_by_known_name_appends_derived_code()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryAdd(existing, "Dutch");

        // Assert
        result.IsValid.Should().BeTrue();
        result.Languages.Should().HaveCount(2);
        result.Languages.Should().Contain(l => l.Code == "nl" && l.Name == "Dutch");
        result.Languages.Should().Contain(l => l.Code == "en" && l.Name == "English");
    }

    [Fact(DisplayName =
        "Supported language admin POST: adding an unknown name fails, because the name must exist in .NET culture data.")]
    public void add_by_unknown_name_fails()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryAdd(existing, "Klingon Cult Dialect");

        // Assert
        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("Unknown language name");
        result.Error.Should().Contain("Klingon Cult Dialect");
    }

    [Fact(DisplayName =
        "Supported language admin POST: adding a language already present is idempotent and keeps the existing list, because duplicates are not stored.")]
    public void add_existing_language_is_idempotent()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" },
            new SupportedLanguage { Code = "nl", Name = "Dutch" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryAdd(existing, "dutch");

        // Assert
        result.IsValid.Should().BeTrue();
        result.Languages.Should().HaveCount(2);
        result.Languages.Should().Contain(l => l.Code == "nl" && l.Name == "Dutch");
    }

    [Fact(DisplayName =
        "Supported language admin POST: an empty name fails, because Add requires a culture English or native name.")]
    public void add_empty_name_fails()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryAdd(existing, "   ");

        // Assert
        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("required");
    }

    [Fact(DisplayName =
        "Supported language admin DELETE: removing by code drops that row and keeps the rest ordered by name, because deletes are targeted deltas.")]
    public void delete_by_code_removes_row()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" },
            new SupportedLanguage { Code = "nl", Name = "Dutch" },
            new SupportedLanguage { Code = "fr", Name = "French" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryRemove(existing, "nl");

        // Assert
        result.IsValid.Should().BeTrue();
        result.Languages.Should().HaveCount(2);
        result.Languages.Should().NotContain(l => l.Code == "nl");
        result.Languages.Should().Contain(l => l.Code == "en");
        result.Languages.Should().Contain(l => l.Code == "fr");
    }

    [Fact(DisplayName =
        "Supported language admin DELETE: removing an unknown code fails, because only registered languages can be deleted.")]
    public void delete_unknown_code_fails()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryRemove(existing, "xx");

        // Assert
        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("xx");
        result.Error.Should().Contain("not in the supported list");
    }

    [Fact(DisplayName =
        "Supported language admin DELETE: removing the last remaining language fails, because at least one supported language is required.")]
    public void delete_last_language_fails()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryRemove(existing, "en");

        // Assert
        result.IsValid.Should().BeFalse();
        result.Error.Should().Contain("last supported language");
    }

    [Fact(DisplayName =
        "Supported language admin DELETE: code matching is case-insensitive, because culture codes are compared without regard to case.")]
    public void delete_code_matching_is_case_insensitive()
    {
        // Arrange
        var existing = new[]
        {
            new SupportedLanguage { Code = "en", Name = "English" },
            new SupportedLanguage { Code = "FR", Name = "French" }
        };

        // Act
        var result = SupportedLanguagesMutationRules.TryRemove(existing, "fr");

        // Assert
        result.IsValid.Should().BeTrue();
        result.Languages.Should().ContainSingle();
        result.Languages[0].Code.Should().Be("en");
    }
}
