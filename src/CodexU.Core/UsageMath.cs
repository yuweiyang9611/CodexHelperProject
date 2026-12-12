namespace CodexU.Core;

/// <summary>Which vendor's price list a model is drawn from.</summary>
public enum ModelLineage
{
    Unknown,
    OpenAi,
    Anthropic,
    Google,
}

public sealed record ModelCreditRate(
    string Model,
    double InputCreditsPerMillion,
    double CachedInputCreditsPerMillion,
    double OutputCreditsPerMillion,
    DateOnly? EffectiveFrom = null,
    string? Source = null,
    string? CatalogVersion = null,
    string MatchMode = "exact");

public sealed record ModelTokenUsage(string Model, TokenBreakdown Tokens);

public sealed record DatedModelTokenUsage(DateOnly Date, string Model, TokenBreakdown Tokens);

public sealed record RateCatalogInfo(
    int SchemaVersion,
    string CatalogVersion,
    string Source,
    DateOnly PublishedOn,
    int RateCount);

public sealed record RateCatalogDocument(
    int SchemaVersion,
    string CatalogVersion,
    string Source,
    DateTimeOffset ExportedAt,
    IReadOnlyList<ModelCreditRate> Rates,
    string? BaseCatalogVersion = null);

public sealed record RateCatalogSnapshot(
    RateCatalogInfo BuiltIn,
    IReadOnlyList<ModelCreditRate> BuiltInRates);

public sealed record ModelCreditUsage(
    string Model,
    TokenBreakdown Tokens,
    double InputCredits,
    double CachedInputCredits,
    double OutputCredits,
    double CachedSavingsCredits,
    IReadOnlyList<RateCreditUsage> RateVersions,
    double CacheWriteCredits = 0)
{
    public double TotalCredits => InputCredits + CachedInputCredits + CacheWriteCredits + OutputCredits;
}

public sealed record RateCreditUsage(
    string CatalogVersion,
    string Source,
    DateOnly? EffectiveFrom,
    TokenBreakdown Tokens,
    double InputCredits,
    double CachedInputCredits,
    double OutputCredits,
    double CachedSavingsCredits,
    double CacheWriteCredits = 0)
{
    public double TotalCredits => InputCredits + CachedInputCredits + CacheWriteCredits + OutputCredits;
}

public sealed record CreditCalculation(
    double CreditsUsed,
    long UnratedTokens,
    IReadOnlyList<ModelCreditUsage> ByModel);

public static class UsageCredits
{
    public const int RateCatalogSchemaVersion = 1;
    public const int MaximumCustomRateCount = 200;
    public const int MaximumCatalogRateCount = 1_000;
    public const string CustomCatalogVersion = "custom";
    public const string CustomCatalogSource = "codexU 用户自定义";
    private const string Catalog2026031Version = "2026.03.1";
    private const string Catalog2026071Version = "2026.07.1";
    private const string Catalog2026071Source = "用户提供的 OpenAI Credits 参考表";
    private const string Catalog2026072Version = "2026.07.2";
    private const string Catalog2026081Version = "2026.08.1";
    private const string Catalog2026082Version = "2026.08.2";
    private const string Catalog2026091Version = "2026.09.1";
    private const string Catalog2026092Version = "2026.09.2";
    private const string Catalog2026101Version = "2026.10.1";
    private const string Catalog2026111Version = "2026.11.1";
    private const string Catalog2026112Version = "2026.11.2";
    private const string Catalog2026121Version = "2026.12.1";
    private const string CatalogGoogle2026121Version = "google-2026.12.1";
    private const string GoogleStandardSource = "Google Gemini Developer API 官方 Standard 价目与发布记录";
    private const string OpenAiSpecializedSource = "OpenAI API 官方专业模型 Standard 短上下文价目与发布记录";
    private const string OpenAiStandardSource = "OpenAI API 官方 Standard 短上下文价目与 Changelog";
    private const string OpenAiSolPromotionSource =
        "OpenAI API 官方 Standard 短上下文价目（GPT-5.6 Sol 促销价，至少持续至 2026-11-21）";
    private const string OpenAiRosalindSource =
        "OpenAI API 官方专业模型价目与 Changelog（GPT-Rosalind 自 2026-10-05 起计费）";
    private const string OpenAi6RosalindSource =
        "OpenAI API 官方专业模型价目与 Changelog（GPT-6 Rosalind 自 2026-10-30 发布）";
    private const string CodexAutoReviewSource =
        "Codex 自动审查：使用 ChatGPT 登录时不计费，按 0 计（OpenAI 价目页未列出单价）";
    private const string BuiltInCatalogSource =
        "内置费率目录（OpenAI API Standard 短上下文、Anthropic、Google Gemini 与历史 Credits 参考表）";
    private const string CatalogAnthropic2026071Version = "anthropic-2026.07.1";
    private const string CatalogAnthropic2026071Source = "Anthropic 公布的 Claude API 价目";
    private const string CatalogAnthropic2026101Version = "anthropic-2026.10.1";
    private const string CatalogAnthropic2026101Source = "Anthropic 官方 Claude API 模型页与发布记录";
    private const string CatalogAnthropic2026111Version = "anthropic-2026.11.1";
    private const string CatalogAnthropic2026111Source = "Anthropic 官方 Claude API 模型页与发布记录（短上下文基础价格）";
    private const string CatalogAnthropic2026112Version = "anthropic-2026.11.2";
    public const string CurrentCatalogVersion = Catalog2026121Version;
    public const string CurrentCatalogSource = BuiltInCatalogSource;

    // Cache writes are priced as a fixed multiple of the model's base input rate
    // rather than quoted per model, so they live here instead of on ModelCreditRate.
    // Keeping them catalog-level means historical rows stay valid unchanged.
    public const double CacheWrite5mMultiplier = 1.25d;
    public const double CacheWrite1hMultiplier = 2d;

    public const double CreditsPerDollar = 25d;
    public const double DefaultAmountPerThousandCredits = 40d;
    public const double CreditsPerTwentyDollars = 500d;
    public const double CreditsPerFortyDollars = 1_000d;
    public const double CreditsPerEightyDollars = 2_000d;

    public static double ToAmount(double credits, double amountPerThousandCredits = DefaultAmountPerThousandCredits)
    {
        var safeCredits = double.IsFinite(credits) ? Math.Max(0, credits) : 0;
        var safeRate = double.IsFinite(amountPerThousandCredits) && amountPerThousandCredits > 0
            ? amountPerThousandCredits
            : DefaultAmountPerThousandCredits;
        return safeCredits / 1_000d * safeRate;
    }

    // Actual price changes append dated rows; retain the prices that truly took effect.
    // Cancelled forecasts are not historical prices (Sonnet 5's Sep 1 increase never happened).
    private static readonly IReadOnlyList<ModelCreditRate> Rates =
    [
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.6-sol", 125d, 12.5d, 750d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.6-terra", 62.5d, 6.25d, 375d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.6-luna", 25d, 2.5d, 150d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.5-cyber", 500d, 50d, 3_000d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.5", 125d, 12.5d, 750d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.4-mini", 18.75d, 1.875d, 113d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.4", 62.5d, 6.25d, 375d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.3-codex", 43.75d, 4.375d, 350d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-5.2", 43.75d, 4.375d, 350d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-image-2.0-image", 200d, 50d, 750d),
        BuiltIn(Catalog2026071Version, Catalog2026071Source, null, "gpt-image-2.0-text", 125d, 31.25d, 250d),

        // OpenAI publishes API prices in USD per million tokens. Credits are the
        // application's stable intermediate unit (25 credits = US$1), so these
        // rows convert the official Standard, short-context prices at ingestion.
        // Keep the original undated rows above: dated rows replay each price change
        // without rewriting usage that predates the official effective date.
        ApiRate(Catalog2026031Version, OpenAiStandardSource, new DateOnly(2026, 3, 17), "gpt-5.4-mini", 0.75d, 0.075d, 4.5d),
        ApiRate(Catalog2026072Version, OpenAiStandardSource, new DateOnly(2026, 7, 30), "gpt-5.6-terra", 2d, 0.2d, 12d),
        ApiRate(Catalog2026072Version, OpenAiStandardSource, new DateOnly(2026, 7, 30), "gpt-5.6-luna", 0.2d, 0.02d, 1.2d),
        ApiRate(Catalog2026081Version, OpenAiStandardSource, new DateOnly(2026, 8, 7), "gpt-5.6-cyber", 12.5d, 1.25d, 75d),
        // Daybreak aliases are intentionally rows rather than permanent canonical
        // mappings: OpenAI says each alias can retarget, so future changes append a
        // dated row and do not reprice historical requests made through the alias.
        ApiRate(Catalog2026081Version, OpenAiStandardSource, new DateOnly(2026, 8, 7), "gpt-daybreak-blue", 5d, 0.5d, 30d),
        ApiRate(Catalog2026081Version, OpenAiStandardSource, new DateOnly(2026, 8, 7), "gpt-daybreak-red", 12.5d, 1.25d, 75d),
        ApiRate(Catalog2026082Version, OpenAiSolPromotionSource, new DateOnly(2026, 8, 21), "gpt-5.6-sol", 4d, 0.4d, 20d),
        ApiRate(Catalog2026082Version, OpenAiSolPromotionSource, new DateOnly(2026, 8, 21), "gpt-daybreak-blue", 4d, 0.4d, 20d),
        ApiRate(Catalog2026091Version, OpenAiStandardSource, new DateOnly(2026, 9, 3), "gpt-6-astra", 10d, 1d, 50d),
        // Official release and Standard short-context pricing: 2026-09-22.
        // https://developers.openai.com/api/docs/changelog
        ApiRate(Catalog2026092Version, OpenAiStandardSource, new DateOnly(2026, 9, 22), "gpt-6-sol", 2d, 0.2d, 10d),
        ApiRate(Catalog2026092Version, OpenAiStandardSource, new DateOnly(2026, 9, 22), "gpt-6-luna", 0.1d, 0.01d, 0.5d),
        // GPT-6.1 Sol is distinct from GPT-6 Sol, including its lower cache-read price.
        ApiRate(Catalog2026101Version, OpenAiStandardSource, new DateOnly(2026, 9, 29), "gpt-6.1-sol", 2d, 0.1d, 10d),
        // Billing begins Oct 5; do not guess a price for the earlier release period.
        ApiRate(Catalog2026101Version, OpenAiRosalindSource, new DateOnly(2026, 10, 5), "gpt-rosalind-research", 5d, 0.5d, 25d),
        ApiRate(Catalog2026111Version, OpenAiStandardSource, new DateOnly(2026, 10, 26), "gpt-6.1-terra", 1d, 0.05d, 5d),
        ApiRate(Catalog2026111Version, OpenAi6RosalindSource, new DateOnly(2026, 10, 30), "gpt-6-rosalind", 15d, 1.5d, 75d),
        // Released 2026-11-17 (API changelog); Standard short-context (<=272K input)
        // prices from the API pricing page. GPT-6.2 Sol keeps GPT-6.1 Sol's prices.
        ApiRate(Catalog2026112Version, OpenAiStandardSource, new DateOnly(2026, 11, 17), "gpt-6.2-astra", 8d, 0.4d, 40d),
        ApiRate(Catalog2026112Version, OpenAiStandardSource, new DateOnly(2026, 11, 17), "gpt-6.2-sol", 2d, 0.1d, 10d),
        ApiRate(Catalog2026121Version, OpenAiStandardSource, new DateOnly(2026, 12, 11), "gpt-6.3-astra", 8d, 0.4d, 40d),
        // The GPT-5.6 Sol promotion ran through November 30.
        ApiRate(Catalog2026121Version, OpenAiStandardSource, new DateOnly(2026, 12, 1), "gpt-5.6-sol", 5d, 0.5d, 30d),
        // The specialized price list quotes each configuration separately.
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 9, 17), "gpt-6-astra-law", 10d, 1d, 50d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 5), "gpt-6-cyber", 20d, 2d, 100d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 17), "gpt-6.2-astra-law", 8d, 0.4d, 40d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 24), "gpt-6-astra-healthcare", 10d, 1d, 50d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 24), "gpt-6.1-sol-healthcare", 2d, 0.1d, 10d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 24), "gpt-6.2-astra-healthcare", 8d, 0.4d, 40d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 11, 24), "gpt-6.2-sol-healthcare", 2d, 0.1d, 10d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 12, 11), "gpt-6.1-terra-healthcare", 1d, 0.05d, 5d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 12, 11), "gpt-6-luna-healthcare", 0.1d, 0.01d, 0.5d),
        ApiRate(Catalog2026121Version, OpenAiSpecializedSource, new DateOnly(2026, 12, 11), "gpt-6.3-astra-healthcare", 8d, 0.4d, 40d),
        // The new promotional rate has no documented start date. Apply it from verification.
        ApiRate(Catalog2026121Version, "OpenAI API 官方专业模型促销价（2026-12-12 核对）",
            new DateOnly(2026, 12, 12), "gpt-6-rosalind", 10d, 1d, 50d),
        // Codex's automatic review runs under this alias rather than a published API
        // model. It is not charged for ChatGPT sign-ins, so count it as free instead of
        // leaving it unrated or borrowing the price of whichever model it points to.
        BuiltIn(Catalog2026112Version, CodexAutoReviewSource, null, "codex-auto-review", 0d, 0d, 0d),

        // Anthropic prices converted at CreditsPerDollar. Store each model's explicit
        // cache-read price: newer versions can differ from the older 0.1x ratio.
        // Legacy dated snapshots resolve through the existing normalization rules.
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-fable-5", 250d, 25d, 1_250d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-mythos-5", 250d, 25d, 1_250d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-opus-5", 125d, 12.5d, 625d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-opus-4-8", 125d, 12.5d, 625d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-opus-4-7", 125d, 12.5d, 625d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-opus-4-6", 125d, 12.5d, 625d),
        // Anthropic cancelled the planned Sep 1 increase on Aug 10. The launch
        // price became standard; the former 75/7.5/375 row was never effective.
        // https://platform.claude.com/docs/en/release-notes/overview#august-10-2026
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-sonnet-5", 50d, 5d, 250d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-sonnet-4-6", 75d, 7.5d, 375d),
        BuiltIn(CatalogAnthropic2026071Version, CatalogAnthropic2026071Source, null, "claude-haiku-4-5", 25d, 2.5d, 125d),
        BuiltIn(CatalogAnthropic2026101Version, CatalogAnthropic2026101Source, new DateOnly(2026, 9, 1), "claude-fable-5-1", 250d, 6.25d, 1_250d),
        BuiltIn(CatalogAnthropic2026101Version, CatalogAnthropic2026101Source, new DateOnly(2026, 9, 1), "claude-mythos-5-1", 250d, 6.25d, 1_250d),
        BuiltIn(CatalogAnthropic2026101Version, CatalogAnthropic2026101Source, new DateOnly(2026, 9, 22), "claude-opus-5-5", 100d, 5d, 500d),
        BuiltIn(CatalogAnthropic2026101Version, CatalogAnthropic2026101Source, new DateOnly(2026, 9, 28), "claude-sonnet-5-5", 50d, 5d, 250d),
        // The October 7 cache-read reduction is a real price change: retain the launch row.
        BuiltIn(CatalogAnthropic2026111Version, CatalogAnthropic2026111Source, new DateOnly(2026, 10, 7), "claude-sonnet-5-5", 50d, 2.5d, 250d),
        // Haiku 5.5's base price applies to requests with <=100K input tokens.
        // Daily aggregates do not preserve request lengths; keep the documented
        // short-context equivalent basis rather than infer a tier from daily totals.
        BuiltIn(CatalogAnthropic2026111Version, CatalogAnthropic2026111Source, new DateOnly(2026, 10, 7), "claude-haiku-5-5", 2.5d, 0.25d, 12.5d),
        // Released 2026-11-09 at US$8 / US$40 per MTok (release notes), cache reads US$0.20.
        // Fable and Mythos 5.2 are one model with the same price; earlier usage stays unrated.
        BuiltIn(CatalogAnthropic2026112Version, CatalogAnthropic2026101Source, new DateOnly(2026, 11, 9), "claude-fable-5-2", 200d, 5d, 1_000d),
        BuiltIn(CatalogAnthropic2026112Version, CatalogAnthropic2026101Source, new DateOnly(2026, 11, 9), "claude-mythos-5-2", 200d, 5d, 1_000d),

        // Argon and Carbon had introductory pricing through November 30.
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 10, 13), "gemini-4-argon", 2d, 0.1d, 10d),
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 11, 10), "gemini-4-carbon", 2d, 0.1d, 10d),
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 11, 12), "gemini-4-hydrogen", 1.5d, 0.075d, 7.5d),
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 11, 18), "gemini-4-neon", 3d, 0.15d, 15d),
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 12, 1), "gemini-4-argon", 4d, 0.2d, 20d),
        ApiRate(CatalogGoogle2026121Version, GoogleStandardSource, new DateOnly(2026, 12, 1), "gemini-4-carbon", 4d, 0.2d, 20d)
    ];

    public static IReadOnlyList<ModelCreditRate> BuiltInRates => Rates;

    public static bool IsBuiltInRate(ModelCreditRate candidate) => Rates.Any(rate =>
        MatchesBuiltInPricing(rate, candidate)
        && string.Equals(rate.Source, candidate.Source, StringComparison.Ordinal)
        && string.Equals(rate.CatalogVersion, candidate.CatalogVersion, StringComparison.Ordinal));

    /// <summary>
    /// Finds the built-in row a candidate is priced identically to, ignoring
    /// provenance. Import uses this to give a row that lost its Source and
    /// CatalogVersion its own identity back, rather than stamping it with the
    /// enclosing document's — which is only ever right for rows from the same
    /// catalog lineage, and the built-in catalog carries more than one.
    /// </summary>
    public static ModelCreditRate? FindBuiltInByPricing(ModelCreditRate candidate) =>
        Rates.FirstOrDefault(rate => MatchesBuiltInPricing(rate, candidate));

    private static bool MatchesBuiltInPricing(ModelCreditRate rate, ModelCreditRate candidate) =>
        string.Equals(
            NormalizeRatePattern(rate.Model, rate.MatchMode),
            NormalizeRatePattern(candidate.Model, candidate.MatchMode),
            StringComparison.Ordinal)
        && rate.EffectiveFrom == candidate.EffectiveFrom
        && string.Equals(rate.MatchMode, candidate.MatchMode, StringComparison.OrdinalIgnoreCase)
        && rate.InputCreditsPerMillion.Equals(candidate.InputCreditsPerMillion)
        && rate.CachedInputCreditsPerMillion.Equals(candidate.CachedInputCreditsPerMillion)
        && rate.OutputCreditsPerMillion.Equals(candidate.OutputCreditsPerMillion);

    public static RateCatalogInfo BuiltInCatalog => new(
        RateCatalogSchemaVersion,
        CurrentCatalogVersion,
        BuiltInCatalogSource,
        new DateOnly(2026, 12, 12),
        Rates.Count);

    public static RateCatalogSnapshot CatalogSnapshot => new(BuiltInCatalog, Rates);

    public static CreditCalculation Calculate(
        IEnumerable<ModelTokenUsage> usages,
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeRateCatalog = false) =>
        Calculate(
            usages.Select(usage => new DatedModelTokenUsage(
                DateOnly.FromDateTime(DateTime.Today),
                usage.Model,
                usage.Tokens)),
            customRates,
            completeRateCatalog);

    public static CreditCalculation Calculate(
        IEnumerable<DatedModelTokenUsage> usages,
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeRateCatalog = false) =>
        CalculateAppliedRates(usages.Select(usage =>
            (usage.Model, usage.Tokens, FindRate(usage.Model, usage.Date, customRates, completeRateCatalog))));

    public static CreditCalculation CalculateAppliedRates(
        IEnumerable<(string Model, TokenBreakdown Tokens, ModelCreditRate? Rate)> usages)
    {
        var ratedModels = new Dictionary<string, RatedModelAccumulator>(StringComparer.Ordinal);
        long unratedTokens = 0;

        foreach (var usage in usages)
        {
            if (usage.Rate is not { } rate)
            {
                unratedTokens += usage.Tokens.VisibleTotalTokens;
                continue;
            }

            var ratedModel = NormalizeModel(usage.Model);
            if (!ratedModels.TryGetValue(ratedModel, out var accumulator))
            {
                accumulator = new RatedModelAccumulator(ratedModel);
                ratedModels.Add(ratedModel, accumulator);
            }

            accumulator.Add(usage.Tokens, rate);
        }

        var rated = ratedModels.Values
            .Select(accumulator => accumulator.ToUsage())
            .ToArray();

        return new CreditCalculation(
            rated.Sum(item => item.TotalCredits),
            unratedTokens,
            rated.OrderByDescending(item => item.TotalCredits).ToArray());
    }

    public static ModelCreditRate? FindRate(
        string? model,
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeRateCatalog = false) =>
        FindRate(model, DateOnly.FromDateTime(DateTime.Today), customRates, completeRateCatalog);

    public static ModelCreditRate? FindRate(
        string? model,
        DateOnly usageDate,
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeRateCatalog = false)
    {
        var normalized = NormalizeModel(model);
        var unaliased = NormalizeRatePattern(model, "prefix");
        var custom = FindMatchingRate(normalized, unaliased, usageDate, customRates, allowPrefix: true);
        if (custom is not null)
        {
            return custom;
        }

        // A pinned catalog suppresses the built-in fallback only for the vendors it
        // actually prices. Suppressing it outright meant importing an OpenAI-only
        // archive — the obvious thing to do when reproducing a historical ChatGPT bill,
        // and import pins unconditionally — left every claude-* model unrated: US$0.00
        // beside a real token count, 0% coverage, and a tray alert asking the user to
        // supply rates they never meant to manage. A snapshot that says nothing about a
        // vendor was never claiming to describe it.
        if (completeRateCatalog && CoversLineageOf(normalized, customRates))
        {
            return null;
        }

        // A research-preview carve-out that belongs to one vendor's lineage. The test
        // was an unanchored substring applied to every model from both runtimes, so any
        // future Anthropic id containing the word would have dropped silently into
        // unrated tokens.
        if (LineageOf(normalized) == ModelLineage.OpenAi
            && normalized.Contains("spark", StringComparison.Ordinal))
        {
            return null;
        }

        return FindMatchingRate(normalized, unaliased, usageDate, Rates, allowPrefix: false);
    }

    /// <summary>
    /// Which vendor's price list a model belongs to. Derived from the id rather than
    /// stored on the rate: ids are already vendor-namespaced, so a tag would be a
    /// second source of truth to keep in step — and every existing pinned catalog and
    /// exported document would need migrating to carry it.
    /// </summary>
    public static ModelLineage LineageOf(string? model)
    {
        var normalized = NormalizeModel(model);
        if (normalized.StartsWith("claude-", StringComparison.Ordinal))
        {
            return ModelLineage.Anthropic;
        }
        if (normalized.StartsWith("gemini-", StringComparison.Ordinal))
        {
            return ModelLineage.Google;
        }

        return normalized.StartsWith("gpt-", StringComparison.Ordinal)
            || normalized.StartsWith("o1", StringComparison.Ordinal)
            || normalized.StartsWith("o3", StringComparison.Ordinal)
            || normalized.StartsWith("o4", StringComparison.Ordinal)
            || normalized.StartsWith("codex", StringComparison.Ordinal)
                ? ModelLineage.OpenAi
                : ModelLineage.Unknown;
    }

    /// <summary>
    /// Whether a pinned catalog means to cover this model.
    ///
    /// The relaxation is deliberately narrow: built-ins come back only when there is
    /// positive evidence the snapshot is vendor-specific and this vendor is not in it.
    /// A catalog whose model names cannot be classified — a private deployment, a
    /// naming scheme this code has not seen — keeps suppressing built-ins exactly as
    /// before, because silently re-pricing a pinned snapshot would be a worse failure
    /// than the one being fixed: it changes numbers the user pinned precisely so they
    /// would not change.
    /// </summary>
    private static bool CoversLineageOf(string normalized, IReadOnlyList<ModelCreditRate>? pinnedRates)
    {
        var lineage = LineageOf(normalized);
        if (lineage == ModelLineage.Unknown)
        {
            return true;
        }

        var pinnedLineages = pinnedRates?
            .Where(rate => rate is not null)
            .Select(rate => LineageOf(rate.Model))
            .Where(pinned => pinned != ModelLineage.Unknown)
            .ToHashSet() ?? [];

        return pinnedLineages.Count == 0 || pinnedLineages.Contains(lineage);
    }

    private static ModelCreditRate? FindMatchingRate(
        string normalized,
        string unaliased,
        DateOnly usageDate,
        IReadOnlyList<ModelCreditRate>? rates,
        bool allowPrefix) => rates?
        .Where(rate => rate.EffectiveFrom is null || rate.EffectiveFrom <= usageDate)
        // Exported/pinned catalogs contain inherited built-in rows alongside user
        // overrides. Preserve the live custom-before-built-in contract after that
        // round trip before applying the usual most-specific-pattern rule.
        .OrderBy(rate => allowPrefix && IsBuiltInRate(rate))
        .ThenByDescending(rate => NormalizeRatePattern(rate.Model, rate.MatchMode).Length)
        .ThenByDescending(rate => rate.EffectiveFrom ?? DateOnly.MinValue)
        .FirstOrDefault(rate => MatchesModel(normalized, unaliased, rate, allowPrefix));

    internal static bool MatchesModel(string normalized, string unaliased, ModelCreditRate rate, bool allowPrefix)
    {
        var rateModel = NormalizeRatePattern(rate.Model, rate.MatchMode);
        return string.Equals(normalized, rateModel, StringComparison.Ordinal)
            || allowPrefix && string.Equals(rate.MatchMode, "prefix", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(unaliased, rateModel, StringComparison.Ordinal)
                    || normalized.StartsWith(rateModel + "-", StringComparison.Ordinal)
                    || unaliased.StartsWith(rateModel + "-", StringComparison.Ordinal));
    }

    public static RateCatalogDocument CreateCatalogDocument(
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeSnapshot = false,
        string? catalogVersion = null,
        string? source = null,
        string? baseCatalogVersion = null)
    {
        var resolvedRates = completeSnapshot
            ? new Dictionary<(string Model, DateOnly? EffectiveFrom), ModelCreditRate>(
                ModelRateVersionKeyComparer.Instance)
            : Rates.ToDictionary(
                rate => (NormalizeRatePattern(rate.Model, rate.MatchMode), rate.EffectiveFrom),
                ModelRateVersionKeyComparer.Instance);
        var customKeys = new HashSet<(string Model, DateOnly? EffectiveFrom)>(ModelRateVersionKeyComparer.Instance);
        var hasCustomRates = false;
        foreach (var customRate in customRates ?? [])
        {
            if (customRate is null)
            {
                throw new ArgumentException("费率目录不能包含 null 项。", nameof(customRates));
            }

            var normalizedModel = NormalizeRatePattern(customRate.Model, customRate.MatchMode);
            var key = (normalizedModel, customRate.EffectiveFrom);
            if (!customKeys.Add(key))
            {
                throw new ArgumentException(
                    $"模型 {customRate.Model} 在同一生效日期存在重复费率。",
                    nameof(customRates));
            }

            var normalizedRate = customRate with
            {
                Model = normalizedModel,
                Source = customRate.Source?.Trim(),
                CatalogVersion = customRate.CatalogVersion?.Trim(),
                MatchMode = string.Equals(customRate.MatchMode, "prefix", StringComparison.OrdinalIgnoreCase)
                    ? "prefix"
                    : "exact"
            };
            if (completeSnapshot)
            {
                normalizedRate = normalizedRate with
                {
                    Source = string.IsNullOrWhiteSpace(normalizedRate.Source)
                        ? source?.Trim()
                        : normalizedRate.Source,
                    CatalogVersion = string.IsNullOrWhiteSpace(normalizedRate.CatalogVersion)
                        ? catalogVersion?.Trim()
                        : normalizedRate.CatalogVersion
                };
            }
            else if (!IsBuiltInRate(normalizedRate))
            {
                hasCustomRates = true;
                normalizedRate = normalizedRate with
                {
                    Source = string.IsNullOrWhiteSpace(normalizedRate.Source)
                        ? CustomCatalogSource
                        : normalizedRate.Source,
                    CatalogVersion = string.IsNullOrWhiteSpace(normalizedRate.CatalogVersion)
                        ? CustomCatalogVersion
                        : normalizedRate.CatalogVersion
                };
            }

            resolvedRates[key] = normalizedRate;
        }

        // Seeded built-in rows for a model the user priced themselves must not
        // outlive that decision. Built-ins now span several effective dates, so a
        // user's undated row would otherwise be silently superseded from the built-in
        // row's start date onward — their own price quietly stops applying on a date
        // they never chose. Only rows they did not supply are dropped.
        var customizedModels = customKeys
            .Select(key => key.Model)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var stale in resolvedRates.Keys
            .Where(key => !customKeys.Contains(key) && customizedModels.Contains(key.Item1))
            .ToArray())
        {
            resolvedRates.Remove(stale);
        }

        var rates = resolvedRates.Values
            .OrderBy(rate => NormalizeRatePattern(rate.Model, rate.MatchMode), StringComparer.Ordinal)
            .ThenBy(rate => rate.EffectiveFrom ?? DateOnly.MinValue)
            .ToArray();
        if (completeSnapshot && rates.Length == 0)
        {
            throw new ArgumentException("完整费率目录至少需要一条费率。", nameof(customRates));
        }

        var documentVersion = completeSnapshot
            ? RequireCatalogLabel(catalogVersion, 40, nameof(catalogVersion))
            : hasCustomRates ? CustomCatalogVersion : CurrentCatalogVersion;
        var documentSource = completeSnapshot
            ? RequireCatalogLabel(source, 200, nameof(source))
            : hasCustomRates ? CustomCatalogSource : CurrentCatalogSource;
        return new RateCatalogDocument(
            RateCatalogSchemaVersion,
            documentVersion,
            documentSource,
            DateTimeOffset.Now,
            rates,
            completeSnapshot ? NormalizeOptionalCatalogLabel(baseCatalogVersion, 40) : CurrentCatalogVersion);
    }

    private static string RequireCatalogLabel(string? value, int maximumLength, string parameterName)
    {
        var normalized = NormalizeOptionalCatalogLabel(value, maximumLength);
        return normalized ?? throw new ArgumentException("完整费率目录的版本和来源不能为空。", parameterName);
    }

    private static string? NormalizeOptionalCatalogLabel(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maximumLength)
        {
            throw new ArgumentException($"费率目录元数据不能超过 {maximumLength} 个字符。", nameof(value));
        }

        return trimmed;
    }

    public static string NormalizeModel(string? model) =>
        ResolveModelAlias(NormalizeModelSyntax(model));

    /// <summary>
    /// Normalizes a persisted rate key without changing the meaning of a family
    /// prefix. Exact rows resolve official aliases, while prefix rows keep the
    /// user's literal family (for example <c>gpt-5.6</c>).
    /// </summary>
    public static string NormalizeRatePattern(string? model, string? matchMode)
    {
        var normalized = NormalizeModelSyntax(model);
        return string.Equals(matchMode, "prefix", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : ResolveModelAlias(normalized);
    }

    private static string NormalizeModelSyntax(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return "unknown";
        }

        var normalized = model.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        if (normalized.EndsWith("-latest", StringComparison.Ordinal))
        {
            normalized = normalized[..^"-latest".Length];
        }

        // Vendors ship an alias and a dated snapshot that price identically —
        // claude-haiku-4-5 and claude-haiku-4-5-20251001 are the same model. Built-in
        // rows are matched exactly, so without collapsing the suffix every snapshot id
        // would need its own row and any id released later would silently go unrated.
        normalized = StripDatedSnapshotSuffix(normalized);

        return normalized;
    }

    private static string ResolveModelAlias(string normalized) =>
        normalized switch
        {
            "gpt-5.2-codex" => "gpt-5.2",
            "gpt-5.6" => "gpt-5.6-sol",
            "gpt-5.3-codex-spark" => "gpt-5.3-codex-spark",
            _ => normalized
        };

    /// <summary>
    /// Drops a trailing <c>-YYYYMMDD</c> or <c>-YYYY-MM-DD</c> snapshot suffix.
    /// OpenAI uses the dashed form while Anthropic commonly uses the compact form.
    /// Only a valid calendar date is removed, so an id that merely ends in digits
    /// keeps them.
    /// </summary>
    private static string StripDatedSnapshotSuffix(string normalized)
    {
        const int CompactSuffixLength = 9; // "-" plus eight digits.
        if (normalized.Length > CompactSuffixLength
            && normalized[^CompactSuffixLength] == '-')
        {
            var compact = normalized.AsSpan(normalized.Length - 8);
            if (TryReadSnapshotDate(compact[..4], compact.Slice(4, 2), compact.Slice(6, 2)))
            {
                return normalized[..^CompactSuffixLength];
            }
        }

        const int DashedSuffixLength = 11; // "-YYYY-MM-DD".
        if (normalized.Length > DashedSuffixLength)
        {
            var dashed = normalized.AsSpan(normalized.Length - DashedSuffixLength);
            if (dashed[0] == '-' && dashed[5] == '-' && dashed[8] == '-'
                && TryReadSnapshotDate(dashed.Slice(1, 4), dashed.Slice(6, 2), dashed.Slice(9, 2)))
            {
                return normalized[..^DashedSuffixLength];
            }
        }

        return normalized;
    }

    private static bool TryReadSnapshotDate(
        ReadOnlySpan<char> yearText,
        ReadOnlySpan<char> monthText,
        ReadOnlySpan<char> dayText)
    {
        if (!int.TryParse(yearText, out var year)
            || !int.TryParse(monthText, out var month)
            || !int.TryParse(dayText, out var day)
            || year < 2000
            || month is < 1 or > 12)
        {
            return false;
        }

        return day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    public static DateTimeOffset? FromUnixTime(long? value)
    {
        if (value is null or <= 0)
        {
            return null;
        }

        try
        {
            return value > 10_000_000_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value)
                : DateTimeOffset.FromUnixTimeSeconds(value.Value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static ModelCreditRate BuiltIn(
        string catalogVersion,
        string source,
        DateOnly? effectiveFrom,
        string model,
        double input,
        double cachedInput,
        double output) =>
        new(model, input, cachedInput, output, effectiveFrom, source, catalogVersion, "exact");

    private static ModelCreditRate ApiRate(
        string catalogVersion,
        string source,
        DateOnly effectiveFrom,
        string model,
        double inputDollars,
        double cachedInputDollars,
        double outputDollars) =>
        BuiltIn(
            catalogVersion,
            source,
            effectiveFrom,
            model,
            inputDollars * CreditsPerDollar,
            cachedInputDollars * CreditsPerDollar,
            outputDollars * CreditsPerDollar);

    // Cache writes bill at a multiple of the model's base input rate. A source that
    // does not report the 5m/1h split leaves both slices at zero, so this adds
    // nothing and the tokens stay priced as plain input.
    private static double CacheWriteCreditsFor(TokenBreakdown tokens, ModelCreditRate rate) =>
        tokens.BillableCacheWrite5mTokens / 1_000_000d * rate.InputCreditsPerMillion * CacheWrite5mMultiplier
        + tokens.BillableCacheWrite1hTokens / 1_000_000d * rate.InputCreditsPerMillion * CacheWrite1hMultiplier;

    private sealed class RatedModelAccumulator(string model)
    {
        private TokenBreakdown _tokens = TokenBreakdown.Zero;
        private double _inputCredits;
        private double _cachedInputCredits;
        private double _cacheWriteCredits;
        private double _outputCredits;
        private double _cachedSavingsCredits;
        private readonly Dictionary<RateVersionKey, RateVersionAccumulator> _rateVersions = [];

        public void Add(TokenBreakdown tokens, ModelCreditRate rate)
        {
            _tokens = _tokens.Add(tokens);
            _inputCredits += tokens.UncachedInputTokens / 1_000_000d * rate.InputCreditsPerMillion;
            _cachedInputCredits += tokens.BillableCachedInputTokens / 1_000_000d * rate.CachedInputCreditsPerMillion;
            _cacheWriteCredits += CacheWriteCreditsFor(tokens, rate);
            _outputCredits += Math.Max(0, tokens.OutputTokens) / 1_000_000d * rate.OutputCreditsPerMillion;
            _cachedSavingsCredits += tokens.BillableCachedInputTokens / 1_000_000d
                * Math.Max(0, rate.InputCreditsPerMillion - rate.CachedInputCreditsPerMillion);

            var key = new RateVersionKey(
                rate.CatalogVersion ?? "未标注版本",
                rate.Source ?? "未标注来源",
                rate.EffectiveFrom);
            if (!_rateVersions.TryGetValue(key, out var rateVersion))
            {
                rateVersion = new RateVersionAccumulator(key);
                _rateVersions.Add(key, rateVersion);
            }

            rateVersion.Add(tokens, rate);
        }

        public ModelCreditUsage ToUsage() => new(
            model,
            _tokens,
            _inputCredits,
            _cachedInputCredits,
            _outputCredits,
            _cachedSavingsCredits,
            _rateVersions.Values
                .OrderBy(item => item.Key.EffectiveFrom ?? DateOnly.MinValue)
                .ThenBy(item => item.Key.CatalogVersion, StringComparer.OrdinalIgnoreCase)
                .Select(item => item.ToUsage())
                .ToArray(),
            _cacheWriteCredits);
    }

    private readonly record struct RateVersionKey(
        string CatalogVersion,
        string Source,
        DateOnly? EffectiveFrom);

    private sealed class RateVersionAccumulator(RateVersionKey key)
    {
        private TokenBreakdown _tokens = TokenBreakdown.Zero;
        private double _inputCredits;
        private double _cachedInputCredits;
        private double _cacheWriteCredits;
        private double _outputCredits;
        private double _cachedSavingsCredits;

        public RateVersionKey Key => key;

        public void Add(TokenBreakdown tokens, ModelCreditRate rate)
        {
            _tokens = _tokens.Add(tokens);
            _inputCredits += tokens.UncachedInputTokens / 1_000_000d * rate.InputCreditsPerMillion;
            _cachedInputCredits += tokens.BillableCachedInputTokens / 1_000_000d * rate.CachedInputCreditsPerMillion;
            _cacheWriteCredits += CacheWriteCreditsFor(tokens, rate);
            _outputCredits += Math.Max(0, tokens.OutputTokens) / 1_000_000d * rate.OutputCreditsPerMillion;
            _cachedSavingsCredits += tokens.BillableCachedInputTokens / 1_000_000d
                * Math.Max(0, rate.InputCreditsPerMillion - rate.CachedInputCreditsPerMillion);
        }

        public RateCreditUsage ToUsage() => new(
            key.CatalogVersion,
            key.Source,
            key.EffectiveFrom,
            _tokens,
            _inputCredits,
            _cachedInputCredits,
            _outputCredits,
            _cachedSavingsCredits,
            _cacheWriteCredits);
    }
}

public static class SubscriptionPricing
{
    public static double? InferMonthlyAmount(
        string? planType,
        AgentRuntime runtime = AgentRuntime.Codex)
    {
        if (string.IsNullOrWhiteSpace(planType))
        {
            return null;
        }

        var normalized = planType.Trim().ToLowerInvariant()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        // The same word means different money per vendor, so never fall through from
        // one table to the other. An unknown plan returns null and the UI uses the
        // manual amount from settings — a wrong number is worse than an absent one,
        // because it silently corrupts the payback multiple.
        return runtime switch
        {
            AgentRuntime.ClaudeCode => InferClaudeAmount(normalized),
            AgentRuntime.Codex => InferChatGptAmount(normalized),
            _ => null
        };
    }

    private static double? InferChatGptAmount(string normalized) => normalized switch
    {
        "free" => 0d,
        "plus" => 20d,
        "prolite" or "pro100" => 100d,
        "pro200" => 200d,
        "pro500" => 500d,
        // Pro now has three monthly tiers. A plain "pro" label does not tell
        // us which one the account pays for; leave it to the manual amount.
        _ => null
    };

    private static double? InferClaudeAmount(string normalized) => normalized switch
    {
        "free" => 0d,
        "pro" => 20d,
        "max5x" or "max5" or "max100" => 100d,
        "ultra" or "max20x" or "max20" or "max200" => 200d,
        // Older clients used "max" for both 5x and 20x subscriptions. A local
        // label alone cannot prove whether it predates the Ultra rename.
        // Team and Enterprise are per-seat and negotiated; guessing a seat price
        // would be inventing the user's bill.
        _ => null
    };
}
