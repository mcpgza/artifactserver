using ArtifactServer.Application.Forms;

namespace ArtifactServer.Tests;

public class SlugGeneratorTests
{
    [Theory]
    [InlineData("Árvíztűrő tükörfúrógép", "arvizturo-tukorfurogep")]
    [InlineData("  Hello,  World!! ", "hello-world")]
    [InlineData("---", "")]
    [InlineData("Q3 2026 / Ügyfél-elégedettség", "q3-2026-ugyfel-elegedettseg")]
    public void Normalize_folds_accents_and_collapses_separators(string input, string expected) =>
        Assert.Equal(expected, SlugGenerator.Normalize(input));

    [Fact]
    public void FromTitle_appends_random_suffix() =>
        Assert.Matches("^feedback-[a-z2-9]{6}$", SlugGenerator.FromTitle("Feedback"));

    [Fact]
    public void FromTitle_falls_back_for_symbol_only_titles() =>
        Assert.StartsWith("form-", SlugGenerator.FromTitle("!!!"));

    [Theory]
    [InlineData("valid-slug", true)]
    [InlineData("Invalid", false)]
    [InlineData("double--dash", false)]
    [InlineData("-leading", false)]
    [InlineData("", false)]
    public void IsValid(string slug, bool expected) => Assert.Equal(expected, SlugGenerator.IsValid(slug));
}
