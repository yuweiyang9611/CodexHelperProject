using CodexU.Core;

namespace CodexU.Core.Tests;

public sealed class DecemberCatalogUpdateTests
{
    [Theory]
    [InlineData("gpt-6.3-astra", 12, 11, 8, 0.4, 40)]
    [InlineData("gpt-6-cyber", 11, 5, 20, 2, 100)]
    [InlineData("gpt-6-astra-law", 9, 17, 10, 1, 50)]
    [InlineData("gpt-6.2-astra-law", 11, 17, 8, 0.4, 40)]
    [InlineData("gpt-6-astra-healthcare", 11, 24, 10, 1, 50)]
    [InlineData("gpt-6.1-sol-healthcare", 11, 24, 2, 0.1, 10)]
    [InlineData("gpt-6.2-astra-healthcare", 11, 24, 8, 0.4, 40)]
    [InlineData("gpt-6.2-sol-healthcare", 11, 24, 2, 0.1, 10)]
    [InlineData("gpt-6.1-terra-healthcare", 12, 11, 1, 0.05, 5)]
    [InlineData("gpt-6-luna-healthcare", 12, 11, 0.1, 0.01, 0.5)]
    [InlineData("gpt-6.3-astra-healthcare", 12, 11, 8, 0.4, 40)]
    [InlineData("gemini-4-argon", 10, 13, 2, 0.1, 10)]
    [InlineData("gemini-4-carbon", 11, 10, 2, 0.1, 10)]
    [InlineData("gemini-4-hydrogen", 11, 12, 1.5, 0.075, 7.5)]
    [InlineData("gemini-4-neon", 11, 18, 3, 0.15, 15)]
    public void NewModelsUseExactDatedRates(string model, int month, int day, double input, double cached, double output)
    {
        var release = new DateOnly(2026, month, day);
        Assert.Null(UsageCredits.FindRate(model, release.AddDays(-1)));
        var rate = Assert.IsType<ModelCreditRate>(UsageCredits.FindRate(model, release));
        Assert.Equal(release, rate.EffectiveFrom);
        Assert.Equal(input * UsageCredits.CreditsPerDollar, rate.InputCreditsPerMillion);
        Assert.Equal(cached * UsageCredits.CreditsPerDollar, rate.CachedInputCreditsPerMillion);
        Assert.Equal(output * UsageCredits.CreditsPerDollar, rate.OutputCreditsPerMillion);
        Assert.Equal(rate, UsageCredits.FindRate($"{model}-{release:yyyy-MM-dd}", release));
        Assert.Equal(rate, UsageCredits.FindRate(model + "-latest", release));
        Assert.Null(UsageCredits.FindRate(model + "-preview", release));
    }

    [Theory]
    [InlineData("gpt-5.6", 1, 4, 0.4, 20, 5, 0.5, 30)]
    [InlineData("gpt-6-rosalind", 12, 15, 1.5, 75, 10, 1, 50)]
    [InlineData("gemini-4-argon", 1, 2, 0.1, 10, 4, 0.2, 20)]
    [InlineData("gemini-4-carbon", 1, 2, 0.1, 10, 4, 0.2, 20)]
    public void DecemberPriceChangesPreservePreviousUsage(string model, int day,
        double previousInput, double previousCached, double previousOutput,
        double input, double cached, double output)
    {
        var boundary = new DateOnly(2026, 12, day);
        var tokens = new TokenBreakdown(2_000_000, 1_000_000, 1_000_000, 0, 3_000_000);
        var result = UsageCredits.Calculate([
            new DatedModelTokenUsage(boundary.AddDays(-1), model, tokens),
            new DatedModelTokenUsage(boundary, model, tokens)
        ]);
        var versions = Assert.Single(result.ByModel).RateVersions;
        Assert.Equal(2, versions.Count);
        var before = Assert.Single(versions, r => r.EffectiveFrom < boundary);
        var after = Assert.Single(versions, r => r.EffectiveFrom == boundary);
        Assert.Equal(previousInput + previousCached + previousOutput, UsageCredits.ToAmount(before.TotalCredits), 8);
        Assert.Equal(input + cached + output, UsageCredits.ToAmount(after.TotalCredits), 8);
    }

    [Fact]
    public void PinnedVendorAndCustomRatesKeepPrecedence()
    {
        var today = new DateOnly(2026, 12, 12);
        ModelCreditRate[] archive = [new("gpt-6.2-astra", 1, 2, 3)];
        Assert.Null(UsageCredits.FindRate("gpt-6.3-astra", today, archive, completeRateCatalog: true));
        Assert.NotNull(UsageCredits.FindRate("gemini-4-neon", today, archive, completeRateCatalog: true));
        var custom = new ModelCreditRate("gemini-4-neon", 4, 1, 5);
        Assert.Same(custom, UsageCredits.FindRate(custom.Model, today, [custom]));
        Assert.Null(UsageCredits.FindRate("gemini-4-carbon", today, [custom], completeRateCatalog: true));
        Assert.Null(UsageCredits.FindRate("gpt-6.3-sol", today));
        Assert.Null(UsageCredits.FindRate("gpt-reserve", today));
    }
}
