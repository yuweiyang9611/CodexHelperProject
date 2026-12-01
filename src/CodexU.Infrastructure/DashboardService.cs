using CodexU.Core;

namespace CodexU.Infrastructure;

public sealed class DashboardService(
    IAppServerClient appServerClient,
    ILocalUsageReader localUsageReader,
    ILocalUsageReader? claudeUsageReader = null,
    QuotaForecastCollector? quotaForecastCollector = null,
    ILocalUsageReader? localAnalysisReader = null,
    ILocalUsageReader? claudeAnalysisReader = null,
    ILocalUsageReader? antigravityUsageReader = null,
    ILocalUsageReader? antigravityAnalysisReader = null) : IDashboardService
{
    private readonly SemaphoreSlim _analysisGate = new(1, 1);
    private readonly Lock _analysisStateGate = new();
    private readonly Dictionary<AgentRuntime, UsageAnalysisQuery> _analysisQueries = [];
    private long _analysisRevision;

    public void InvalidateUsageAnalysis()
    {
        lock (_analysisStateGate)
        {
            _analysisRevision++;
            _analysisQueries.Clear();
        }
    }

    public static DashboardService CreateDefault(
        string? configuredCodexHome = null,
        bool incrementalIndexEnabled = true,
        string? defaultWorkspace = null,
        bool showSubagents = false,
        string? codexExecutable = null,
        IReadOnlyList<ModelCreditRate>? customRates = null,
        bool completeRateCatalog = false,
        string? applicationDataDirectory = null,
        string? claudeDesktopUsageTranscript = null,
        bool claudeCliQuotaEnabled = false)
    {
        var paths = CodexPaths.Discover(configuredCodexHome);
        return new DashboardService(
            new CodexAppServerClient(codexExecutable),
            new CodexLocalUsageReader(
                paths,
                incrementalIndexEnabled,
                defaultWorkspace,
                showSubagents,
                customRates,
                completeRateCatalog,
                applicationDataDirectory),
            new ClaudeCodeUsageReader(
                paths,
                defaultWorkspace,
                showSubagents,
                customRates,
                completeRateCatalog,
                applicationDataDirectory,
                incrementalIndexEnabled,
                claudeDesktopUsageTranscript,
                // Only the dashboard reader queries the CLI; the analysis reader below
                // never needs quota, so it must not start extra CLI processes.
                claudeCliQuotaEnabled ? ClaudeCliQuotaCollector.ForDataDirectory(applicationDataDirectory) : null),
            new QuotaForecastCollector(new QuotaSampleStore(applicationDataDirectory)),
            new CodexLocalUsageReader(paths, incrementalIndexEnabled, null, showSubagents,
                customRates, completeRateCatalog, applicationDataDirectory),
            new ClaudeCodeUsageReader(paths, null, showSubagents, customRates,
                completeRateCatalog, applicationDataDirectory, incrementalIndexEnabled, claudeDesktopUsageTranscript),
            new AntigravityUsageReader(paths, defaultWorkspace, customRates, completeRateCatalog,
                applicationDataDirectory, incrementalIndexEnabled),
            string.IsNullOrWhiteSpace(defaultWorkspace) ? null : new AntigravityUsageReader(paths, null, customRates, completeRateCatalog,
                applicationDataDirectory, incrementalIndexEnabled));
    }

    public async Task<DashboardSnapshot> LoadAsync(
        AgentRuntime runtime = AgentRuntime.Codex,
        CancellationToken cancellationToken = default)
    {
        // A refresh starts a new read revision, including when the source fails.
        InvalidateUsageAnalysis();
        if (runtime == AgentRuntime.Antigravity)
        {
            var (antigravity, failed) = await ReadLocalSafelyAsync(
                antigravityUsageReader,
                AgentRuntime.Antigravity,
                cancellationToken);
            return ToDashboard(runtime, antigravity) with { LocalReadFailed = failed };
        }

        if (runtime == AgentRuntime.ClaudeCode)
        {
            var (claude, failed) = await ReadLocalSafelyAsync(
                claudeUsageReader,
                AgentRuntime.ClaudeCode,
                cancellationToken);
            return await WithForecastsAsync(
                ToDashboard(runtime, claude) with { LocalReadFailed = failed },
                new QuotaReading(claude.PrimaryQuota, claude.PrimaryQuota?.Source ?? QuotaForecastCollector.StatuslineSource),
                new QuotaReading(claude.SecondaryQuota, claude.SecondaryQuota?.Source ?? QuotaForecastCollector.StatuslineSource),
                cancellationToken);
        }

        var appServerTask = ReadAppServerSafelyAsync(cancellationToken);
        var localTask = ReadLocalSafelyAsync(localUsageReader, AgentRuntime.Codex, cancellationToken);
        await Task.WhenAll(appServerTask, localTask);

        var appServer = await appServerTask;
        var (local, localFailed) = await localTask;
        var diagnostics = appServer.Diagnostics.Concat(local.Diagnostics).Distinct().ToList();
        var primary = Prefer(appServer.PrimaryQuota, local.PrimaryQuota);
        var secondary = Prefer(appServer.SecondaryQuota, local.SecondaryQuota);
        var snapshot = new DashboardSnapshot(
            runtime,
            DateTimeOffset.Now,
            MergeAccount(appServer.Account, local.Account),
            primary.Window,
            secondary.Window,
            local.Tokens,
            local.Tasks,
            local.DailyUsage,
            local.Projects,
            local.Tools,
            local.Skills,
            local.Sources,
            local.Models,
            local.Goals,
            local.TaskLifecycle,
            local.IndexStatus,
            diagnostics.Distinct().ToArray(), History: local.History, AnalysisData: local.AnalysisData)
        { LocalReadFailed = localFailed };
        return await WithForecastsAsync(snapshot, primary, secondary, cancellationToken);
    }

    /// <summary>
    /// The app server is authoritative when it answers; local rollouts are the
    /// fallback. Which one it was has to travel with the reading, because a burn rate
    /// measured across a switch between the two would be comparing two different
    /// measurements rather than tracking one.
    /// </summary>
    private static QuotaReading Prefer(RateLimitWindow? appServer, RateLimitWindow? local) => appServer is not null
        ? new QuotaReading(appServer, QuotaForecastCollector.AppServerSource)
        : local is not null
            ? new QuotaReading(local, QuotaForecastCollector.LocalSource)
            : QuotaReading.None;

    private async Task<DashboardSnapshot> WithForecastsAsync(
        DashboardSnapshot snapshot,
        QuotaReading primary,
        QuotaReading secondary,
        CancellationToken cancellationToken)
    {
        if (quotaForecastCollector is null)
        {
            return snapshot;
        }

        try
        {
            var (primaryForecast, secondaryForecast) = await quotaForecastCollector.RecordAsync(
                snapshot.Runtime,
                primary,
                secondary,
                snapshot.RefreshedAt,
                cancellationToken);
            return snapshot with
            {
                PrimaryForecast = primaryForecast,
                SecondaryForecast = secondaryForecast
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A forecast is an extra on top of the dashboard; losing one is not a
            // reason to fail the refresh that carries every other figure.
            return snapshot;
        }
    }

    private static AccountSnapshot? MergeAccount(AccountSnapshot? appServer, AccountSnapshot? local)
    {
        if (appServer is null)
        {
            return local;
        }

        if (local is null)
        {
            return appServer;
        }

        return new AccountSnapshot(
            FirstNonBlank(appServer.AccountType, local.AccountType),
            FirstNonBlank(appServer.PlanType, local.PlanType),
            FirstNonBlank(appServer.Email, local.Email),
            appServer.IsAuthenticated || local.IsAuthenticated,
            // Only ever merges the two Codex sources; stated rather than defaulted so
            // the plan-price table cannot be chosen by accident.
            AgentRuntime.Codex);
    }

    private static string? FirstNonBlank(string? preferred, string? fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;

    private static DashboardSnapshot ToDashboard(AgentRuntime runtime, LocalUsageSnapshot local) => new(
        runtime,
        DateTimeOffset.Now,
        local.Account,
        local.PrimaryQuota,
        local.SecondaryQuota,
        local.Tokens,
        local.Tasks,
        local.DailyUsage,
        local.Projects,
        local.Tools,
        local.Skills,
        local.Sources,
        local.Models,
        local.Goals,
        local.TaskLifecycle,
        local.IndexStatus,
        local.Diagnostics, History: local.History, AnalysisData: local.AnalysisData,
        ClaudeDesktopQueryObservedAt: local.ClaudeDesktopQueryObservedAt,
        ClaudeQuotaState: local.ClaudeQuotaState);

    public async Task<UsageAnalysisResult> QueryUsageAsync(UsageAnalysisRequest request, CancellationToken cancellationToken = default)
    {
        UsageAnalysisQuery.Validate(request);
        var reader = request.Runtime switch
        {
            AgentRuntime.Codex => localAnalysisReader ?? localUsageReader,
            AgentRuntime.ClaudeCode => claudeAnalysisReader ?? claudeUsageReader ?? throw new InvalidOperationException("Claude Code 用量来源不可用。"),
            AgentRuntime.Antigravity => antigravityAnalysisReader ?? antigravityUsageReader ?? throw new InvalidOperationException("Antigravity 用量来源不可用。"),
            _ => throw new ArgumentException("不支持的工具。", nameof(request))
        };
        await _analysisGate.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long revision;
                UsageAnalysisQuery? query;
                lock (_analysisStateGate)
                {
                    revision = _analysisRevision;
                    _analysisQueries.TryGetValue(request.Runtime, out query);
                }
                if (query is null)
                {
                    // Failed reads are never cached or disguised as empty results.
                    var local = await reader.ReadAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (local.AnalysisData is null)
                        throw new InvalidOperationException("本机用量读取未完成，暂不能查询明细。" + string.Join("；", local.Diagnostics));
                    query = new UsageAnalysisQuery(local.AnalysisData, local.Diagnostics);
                }
                var result = query.Execute(request);
                cancellationToken.ThrowIfCancellationRequested();
                lock (_analysisStateGate)
                {
                    if (revision != _analysisRevision) continue;
                    _analysisQueries[request.Runtime] = query;
                    return result;
                }
            }
        }
        finally { _analysisGate.Release(); }
    }

    private async Task<AppServerSnapshot> ReadAppServerSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await appServerClient.ReadAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new AppServerSnapshot(
                null,
                null,
                null,
                [$"Codex app-server 读取失败：{exception.Message}"]);
        }
    }

    private static async Task<(LocalUsageSnapshot Snapshot, bool Failed)> ReadLocalSafelyAsync(
        ILocalUsageReader? reader,
        AgentRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (reader is null)
        {
            return (ToLocalSnapshot(DashboardSnapshot.Empty(runtime, $"{runtime} 本机数据适配器不可用")), false);
        }

        try
        {
            return (await reader.ReadAsync(cancellationToken), false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (ToLocalSnapshot(DashboardSnapshot.Empty(runtime, $"本机数据读取失败：{exception.Message}")), true);
        }
    }

    private static LocalUsageSnapshot ToLocalSnapshot(DashboardSnapshot empty) => new(
        null,
        null,
        null,
        empty.Tokens,
        empty.Tasks,
        empty.DailyUsage,
        empty.Projects,
        empty.Tools,
        empty.Skills,
        empty.Sources,
        empty.Models,
        empty.Goals,
        empty.TaskLifecycle,
        empty.IndexStatus,
        empty.Diagnostics);
}
