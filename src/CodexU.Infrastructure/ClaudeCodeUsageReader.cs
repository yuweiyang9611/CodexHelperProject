using System.Text.Json;
using CodexU.Core;

namespace CodexU.Infrastructure;

public sealed partial class ClaudeCodeUsageReader(
    CodexPaths paths,
    string? defaultWorkspace = null,
    bool showSubagents = false,
    IReadOnlyList<ModelCreditRate>? customRates = null,
    bool completeRateCatalog = false,
    string? applicationDataDirectory = null,
    bool incrementalIndexEnabled = true,
    string? claudeDesktopUsageTranscript = null,
    ClaudeCliQuotaCollector? cliQuotaCollector = null) : ILocalUsageReader
{
    private const long MaximumTaskFileLength = 2 * 1024 * 1024;

    public async Task<LocalUsageSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.Now;
        var todayDate = DateOnly.FromDateTime(now.Date);
        var sevenDayStart = todayDate.AddDays(-6);
        var tools = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var skills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var parsedFiles = 0;
        var skippedFiles = 0;
        var skippedLines = 0;
        var usageEvents = 0;
        var assistantMessages = 0;
        var rateLimitHits = 0;
        var diagnostics = new List<string>();

        var attributed = new List<AttributedUsage>();
        var (sources, indexStatus, conflicts, failures, retained, history) = await ReadSourcesAsync(diagnostics, cancellationToken);
        if (!string.IsNullOrWhiteSpace(defaultWorkspace) && sources.Values.Any(s => Summarize(s).Any(e => e.Event.Workspace is null)))
            diagnostics.Add("工作区覆盖不足：部分 Claude 消息缺少项目归属，已从指定工作区统计排除");
        skippedFiles = failures;
        parsedFiles = sources.Count;
        foreach (var (sourceId, source) in sources)
        {
            skippedLines += source.SkippedLines;
            foreach (var summary in Summarize(source))
            {
                var item = summary.Event;
                if (!WorkspaceScope.Contains(defaultWorkspace, item.Workspace)) continue;
                assistantMessages += summary.Count;
                var date = DateOnly.FromDateTime(item.Timestamp.ToLocalTime().Date);
                if (item.Throttled && date >= sevenDayStart && date <= todayDate) rateLimitHits += summary.Count;
                foreach (var pair in item.Tools) tools[pair.Key] = tools.GetValueOrDefault(pair.Key) + pair.Value;
                foreach (var pair in item.Skills) skills[pair.Key] = skills.GetValueOrDefault(pair.Key) + pair.Value;
                if (item.Tokens is not { } tokens || item.Model is not { } model) continue;
                usageEvents += summary.UsageCount;
                attributed.Add(new(sourceId, WorkspaceScope.NormalizeStoredPath(item.Workspace), date, model, tokens, summary.UsageCount, item.Branch, history?.Kind(sourceId) ?? "live",
                    source.Identity is null ? "unknown" : source.Identity.Contains("/agent:", StringComparison.Ordinal) ? "subagents" : "tasks",
                    ParentSessionId: source.Identity is { } identity && identity.IndexOf("/agent:", StringComparison.Ordinal) is var agentStart && agentStart > 0
                        ? identity[..agentStart] : null, AvailableFields: item.AvailableFields, LastActiveAt: summary.LastActiveAt));
            }
        }

        var quality = skippedFiles > 0 || skippedLines > 0 || conflicts > 0
            ? DataQuality.Partial
            : usageEvents == 0 ? DataQuality.Unavailable : DataQuality.Detailed;
        var (account, primary, secondary, quotaDiagnostic, queryObservedAt, quotaState) = await ReadQuotaSnapshotAsync(cancellationToken);
        diagnostics.Add($"Claude transcripts：已聚合 {parsedFiles} 个文件、{assistantMessages} 条 assistant 消息、{usageEvents} 条 usage");
        diagnostics.Add(quotaDiagnostic);
        if (rateLimitHits > 0)
        {
            diagnostics.Add(
                $"Claude 额度：近 7 天有 {rateLimitHits} 次请求被限流（HTTP 429）。这是本机唯一的额度信号，"
                + "只说明当时已用满，无法据此推算余量。");
        }
        if (skippedFiles > 0)
        {
            diagnostics.Add($"Claude transcripts：{skippedFiles} 个文件读取失败，统计标记为部分数据");
        }
        if (skippedLines > 0)
        {
            diagnostics.Add("Claude transcript 包含无效行或超限行（单行超过 4 MiB），已跳过");
            diagnostics.Add($"Claude transcripts：{skippedLines} 行无效或过大，已跳过且保留同文件内其余统计");
        }

        var taskItems = ReadTasksSafely(showSubagents, diagnostics);
        var projection = await UsageHistoryProjection.BuildAsync(AgentRuntime.ClaudeCode, attributed,
            applicationDataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "codexU"),
            defaultWorkspace, quality, customRates, completeRateCatalog, retained, conflicts, cancellationToken);
        UsageHistoryProjection.AddPricingDiagnostics(projection.Tokens.Lifetime, diagnostics);
        return new LocalUsageSnapshot(
            account,
            primary,
            secondary,
            projection.Tokens,
            taskItems,
            projection.Daily,
            projection.Projects,
            Rank(tools, ToolCategory),
            Rank(skills, _ => "Skill"),
            [new RankedUsage("claude-transcript", "Claude transcript", assistantMessages, null, null, "Local")],
            projection.Models,
            [],
            TaskLifecycleStats.Empty,
            indexStatus,
            diagnostics.Distinct().ToArray(),
            projection.History,
            projection.AnalysisData,
            queryObservedAt,
            quotaState);
    }

    private static bool IsAssistantMessage(JsonElement root, out JsonElement message)
    {
        message = default;
        if (!string.Equals(ReadString(root, "type"), "assistant", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        message = root.TryGetProperty("message", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;
        return true;
    }

    private static bool TryReadUsage(
        JsonElement root,
        JsonElement message,
        out string model,
        out TokenBreakdown tokens)
    {
        model = ReadString(message, "model") ?? ReadString(root, "model") ?? "claude-unknown";
        var usage = message.TryGetProperty("usage", out var messageUsage) && messageUsage.ValueKind == JsonValueKind.Object
            ? messageUsage
            : root.TryGetProperty("usage", out var rootUsage) && rootUsage.ValueKind == JsonValueKind.Object
                ? rootUsage
                : default;
        if (usage.ValueKind != JsonValueKind.Object)
        {
            tokens = TokenBreakdown.Zero;
            return false;
        }

        var directInput = ReadTokenCount(usage, "input_tokens");
        var cacheCreation = ReadTokenCount(usage, "cache_creation_input_tokens");
        var cacheRead = ReadTokenCount(usage, "cache_read_input_tokens");
        var output = ReadTokenCount(usage, "output_tokens");

        // cache_creation carries the per-TTL split. Writes bill above the base input
        // rate — 5 minute at 1.25x, 1 hour at 2x — so folding them into plain input
        // under-reports the cost. Fall back to the flat total when the nested object
        // is absent, and treat anything unaccounted for as the cheaper 5 minute tier
        // rather than inflating the estimate.
        var (cacheWrite5m, cacheWrite1h) = ReadCacheCreationSplit(usage, cacheCreation);

        var totalInput = Math.Max(0, directInput) + Math.Max(0, cacheCreation) + Math.Max(0, cacheRead);
        tokens = new TokenBreakdown(
            totalInput,
            Math.Max(0, cacheRead),
            Math.Max(0, output),
            0,
            totalInput + Math.Max(0, output),
            cacheWrite5m,
            cacheWrite1h);
        return tokens.VisibleTotalTokens > 0;
    }

    private static (long CacheWrite5m, long CacheWrite1h) ReadCacheCreationSplit(
        JsonElement usage,
        long cacheCreationTotal)
    {
        var total = Math.Max(0, cacheCreationTotal);
        if (!usage.TryGetProperty("cache_creation", out var creation)
            || creation.ValueKind != JsonValueKind.Object)
        {
            return (total, 0);
        }

        var oneHour = Math.Max(0, ReadTokenCount(creation, "ephemeral_1h_input_tokens"));
        var fiveMinute = Math.Max(0, ReadTokenCount(creation, "ephemeral_5m_input_tokens"));
        if (oneHour + fiveMinute <= 0)
        {
            return (total, 0);
        }

        // The flat counter is authoritative for the total; give any remainder to the
        // cheaper tier so a newly added TTL bucket cannot silently overstate cost.
        oneHour = Math.Min(oneHour, total);
        fiveMinute = Math.Max(0, total - oneHour);
        return (fiveMinute, oneHour);
    }

    private static UsageBreakdownFields ReadAvailableFields(JsonElement root, JsonElement message)
    {
        var usage = message.TryGetProperty("usage", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested : root.TryGetProperty("usage", out var direct) && direct.ValueKind == JsonValueKind.Object ? direct : default;
        if (usage.ValueKind != JsonValueKind.Object) return UsageBreakdownFields.None;
        static bool Has(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) && count >= 0;
        var fields = UsageBreakdownFields.None;
        if (Has(usage, "input_tokens") && Has(usage, "cache_creation_input_tokens") && Has(usage, "cache_read_input_tokens"))
            fields |= UsageBreakdownFields.Input;
        if (Has(usage, "cache_read_input_tokens")) fields |= UsageBreakdownFields.CachedInput;
        if (Has(usage, "output_tokens")) fields |= UsageBreakdownFields.Output;
        if (Has(usage, "cache_creation_input_tokens"))
        {
            var total = usage.GetProperty("cache_creation_input_tokens").GetInt64();
            if (total == 0) fields |= UsageBreakdownFields.CacheWrite5m | UsageBreakdownFields.CacheWrite1h;
            else if (usage.TryGetProperty("cache_creation", out var creation)
                && Has(creation, "ephemeral_5m_input_tokens") && Has(creation, "ephemeral_1h_input_tokens")
                && creation.GetProperty("ephemeral_5m_input_tokens").GetInt64() + creation.GetProperty("ephemeral_1h_input_tokens").GetInt64() == total)
                fields |= UsageBreakdownFields.CacheWrite5m | UsageBreakdownFields.CacheWrite1h;
        }
        return fields;
    }

    private static void CountTools(
        JsonElement message,
        Dictionary<string, int> tools,
        Dictionary<string, int> skills)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in content.EnumerateArray())
        {
            if (!string.Equals(ReadString(item, "type"), "tool_use", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            tools[name] = tools.GetValueOrDefault(name) + 1;
            if (!string.Equals(name, "Skill", StringComparison.OrdinalIgnoreCase)
                || !item.TryGetProperty("input", out var input)
                || input.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var skill = ReadString(input, "skill") ?? ReadString(input, "name");
            if (!string.IsNullOrWhiteSpace(skill))
            {
                skills[skill] = skills.GetValueOrDefault(skill) + 1;
            }
        }
    }

    private async Task<(AccountSnapshot? Account, RateLimitWindow? Primary, RateLimitWindow? Secondary,
        string Diagnostic, DateTimeOffset? QueryObservedAt, ClaudeQuotaState State)>
        ReadQuotaSnapshotAsync(CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();
        var cli = cliQuotaCollector is null ? null : await cliQuotaCollector.ReadAsync(cancellationToken);
        var cliStatus = cli?.Status ?? ClaudeCliQuotaStatus.Disabled;
        var queried = string.IsNullOrWhiteSpace(claudeDesktopUsageTranscript) ? null
            : await new ClaudeDesktopToolUsageReader(claudeDesktopUsageTranscript).ReadAsync(now, cancellationToken);
        var queryObservedAt = queried?.ObservedAt <= now ? queried.ObservedAt : null;
        var queryStatus = queried?.Status ?? ClaudeTranscriptStatus.Unbound;
        if (cli is { Success: true } && (queried is not { Success: true } || !(queried.ObservedAt > cli.ObservedAt)))
        {
            // A successful background CLI query is a whole measurement with real
            // reset times. Like a native Desktop result, an empty one must not
            // acquire old windows from another source; a newer Desktop result wins.
            return (null, cli.Primary, cli.Secondary, WithQueryDiagnostic(cli.Diagnostic, queried), queryObservedAt,
                new(ClaudeQuotaSource.CliQuery, queryStatus, false, cliStatus));
        }
        if (queried is { Success: true })
        {
            // An explicitly bound, fresh native result owns the entire measurement.
            // A successful empty result must not acquire old windows from another source.
            return (null, queried.Primary, queried.Secondary, WithCliDiagnostic(queried.Diagnostic, cli), queryObservedAt,
                new(ClaudeQuotaSource.DesktopQuery, queryStatus, false, cliStatus));
        }
        var statusline = await ReadStatuslineQuotaAsync(now, cancellationToken);
        var desktop = await new ClaudeDesktopQuotaReader(paths.ClaudeDesktopDataDirectory).ReadAsync(now, cancellationToken);
        if (desktop.HasQuota && (!statusline.HasQuota || desktop.MeasuredAt > statusline.MeasuredAt))
        {
            // These sources do not share an authenticated account identity. Choose
            // one whole measurement, never fill a missing window or plan from the
            // other source (a missing 5h window can be intentional on some plans).
            return (null, desktop.Primary, desktop.Secondary,
                WithCliDiagnostic(WithQueryDiagnostic(desktop.Diagnostic, queried), cli), queryObservedAt,
                new(ClaudeQuotaSource.DesktopHistory, queryStatus, false, cliStatus));
        }
        var diagnostic = string.IsNullOrEmpty(desktop.Diagnostic)
            ? statusline.Diagnostic : statusline.Diagnostic + "；" + desktop.Diagnostic;
        return (statusline.Account, statusline.Primary, statusline.Secondary,
            WithCliDiagnostic(WithQueryDiagnostic(diagnostic, queried), cli), queryObservedAt,
            new(statusline.HasQuota ? ClaudeQuotaSource.StatusLine : ClaudeQuotaSource.None, queryStatus, desktop.Expired, cliStatus));
    }

    private static string WithQueryDiagnostic(string diagnostic, ClaudeDesktopToolUsageReadResult? queried) =>
        queried is null ? diagnostic : queried.Diagnostic + "；" + diagnostic;

    private static string WithCliDiagnostic(string diagnostic, ClaudeCliQuotaReading? cli) =>
        cli is null ? diagnostic : cli.Diagnostic + "；" + diagnostic;

    private sealed record StatuslineQuota(AccountSnapshot? Account, RateLimitWindow? Primary,
        RateLimitWindow? Secondary, DateTimeOffset? MeasuredAt, string Diagnostic)
    {
        internal bool HasQuota => Primary is not null || Secondary is not null;
    }

    private async Task<StatuslineQuota> ReadStatuslineQuotaAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var dataDirectory = applicationDataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "codexU");
        var candidates = new[]
        {
            Path.Combine(dataDirectory, "claude-code", "statusline-snapshot.json"),
            Path.Combine(paths.ClaudeDirectory, "statusline-snapshot.json")
        };
        StatuslineQuota? best = null;
        var diagnostics = new List<string>();
        foreach (var path in candidates.Where(File.Exists))
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
                var first = ReadQuota(root, "primary") ?? ReadQuota(root, "fiveHour") ?? ReadQuota(root, "five_hour");
                var second = ReadQuota(root, "secondary") ?? ReadQuota(root, "sevenDay") ?? ReadQuota(root, "seven_day");
                var classified = RateLimitWindowClassifier.Classify(first, second);
                var plan = ReadString(root, "planType") ?? ReadString(root, "plan");
                var account = new AccountSnapshot("claude-code", plan, null, true, AgentRuntime.ClaudeCode);
                var sampledAt = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
                // Prefer the collector's timestamp: copying an old snapshot must
                // not make it newer than a genuinely recent Desktop measurement.
                if (root.TryGetProperty("capturedAt", out var capturedAt))
                {
                    if (capturedAt.ValueKind != JsonValueKind.String
                        || !DateTimeOffset.TryParse(capturedAt.GetString(), out sampledAt)) throw new JsonException();
                }
                if (sampledAt > now.AddMinutes(5))
                {
                    diagnostics.Add("Claude statusLine 额度：采样时间在未来，已忽略");
                    continue;
                }
                var primary = QuotaFreshness.KeepCurrent(classified.FiveHour, sampledAt, now) is { } five
                    ? five with { MeasuredAt = sampledAt } : null;
                var secondary = QuotaFreshness.KeepCurrent(classified.SevenDay, sampledAt, now) is { } seven
                    ? seven with { MeasuredAt = sampledAt } : null;
                var staleCount = (classified.FiveHour is not null && primary is null ? 1 : 0)
                    + (classified.SevenDay is not null && secondary is null ? 1 : 0);
                var diagnostic = "Claude statusLine 额度：已读取快照"
                    + (staleCount > 0 ? $"；已忽略 {staleCount} 个过期额度窗口" : string.Empty);
                var candidate = new StatuslineQuota(account, primary, secondary, sampledAt, diagnostic);
                if (best is null || candidate.HasQuota && !best.HasQuota
                    || candidate.HasQuota == best.HasQuota && candidate.MeasuredAt > best.MeasuredAt) best = candidate;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                diagnostics.Add("Claude statusLine 额度：快照无法读取，继续检查其他可用来源");
            }
        }
        if (best is not null)
            return best with { Diagnostic = string.Join("；", diagnostics.Prepend(best.Diagnostic)) };
        return new(null, null, null, null, diagnostics.Count > 0 ? string.Join("；", diagnostics)
            : "Claude statusLine：尚未接入额度数据。终端 Claude Code 可配置 tools/claude-statusline-snapshot.mjs；"
            + "Desktop Code 的可用历史采样会自动读取。没有可用来源时显示 --。");
    }

    private static RateLimitWindow? ReadQuota(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var used = ReadDouble(value, "usedPercent");
        if (used is null)
        {
            var remaining = ReadDouble(value, "remainingPercent");
            used = remaining is null ? null : 100d - remaining;
        }
        if (used is null || !double.IsFinite(used.Value)) return null;
        var rawDuration = ReadLong(value, "windowDurationMinutes");
        int? duration = rawDuration > 0 && rawDuration <= int.MaxValue ? (int)rawDuration : null;
        DateTimeOffset? reset = DateTimeOffset.TryParse(ReadString(value, "resetsAt"), out var parsed) ? parsed : null;
        return new RateLimitWindow(Math.Clamp(used.Value, 0, 100), duration, reset);
    }

    private IReadOnlyList<TaskItem> ReadTasksSafely(bool includeSubagents, List<string> diagnostics)
    {
        var tasksDirectory = Path.Combine(paths.ClaudeDirectory, "tasks");
        if (!Directory.Exists(tasksDirectory))
        {
            diagnostics.Add("Claude tasks：未找到任务目录");
            return [];
        }

        var result = new List<TaskItem>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(tasksDirectory, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    if (new FileInfo(file).Length > MaximumTaskFileLength)
                    {
                        diagnostics.Add($"跳过 Claude task：{Path.GetFileName(file)} · 文件超过 2 MB");
                        continue;
                    }
                    using var document = JsonDocument.Parse(File.ReadAllText(file));
                    foreach (var item in EnumerateTaskObjects(document.RootElement))
                    {
                        var subagent = ReadBoolean(item, "isSubagent") || ReadBoolean(item, "subagent");
                        if (subagent && !includeSubagents) continue;
                        var title = ReadString(item, "subject") ?? ReadString(item, "title") ?? ReadString(item, "name");
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        var status = ReadString(item, "status") ?? "pending";
                        var kind = status.ToLowerInvariant() switch
                        {
                            "completed" or "done" => TaskColumnKind.Done,
                            "in_progress" or "in-progress" or "active" => TaskColumnKind.Active,
                            "scheduled" => TaskColumnKind.Scheduled,
                            _ => TaskColumnKind.Pending
                        };
                        result.Add(new TaskItem(
                            ReadString(item, "id") ?? $"claude-{result.Count + 1}",
                            title.Trim(),
                            "Claude Code",
                            ReadTimestamp(item, out _),
                            null,
                            kind,
                            subagent ? "子代理任务" : null));
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    diagnostics.Add($"跳过 Claude task：{Path.GetFileName(file)} · {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add($"Claude tasks 枚举失败：{exception.Message}");
        }

        diagnostics.Add($"Claude tasks：已读取 {result.Count} 项");
        return result.OrderByDescending(item => item.UpdatedAt).Take(100).ToArray();
    }

    private static IEnumerable<JsonElement> EnumerateTaskObjects(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray()) if (item.ValueKind == JsonValueKind.Object) yield return item;
            yield break;
        }
        if (root.ValueKind != JsonValueKind.Object) yield break;
        if (root.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tasks.EnumerateArray()) if (item.ValueKind == JsonValueKind.Object) yield return item;
        }
        else
        {
            yield return root;
        }
    }

    private static RankedUsage[] Rank(Dictionary<string, int> source, Func<string, string> category) => source
        .OrderByDescending(pair => pair.Value)
        .Take(10)
        .Select(pair => new RankedUsage(pair.Key, pair.Key, pair.Value, null, null, category(pair.Key)))
        .ToArray();

    private static string ToolCategory(string name) => name.ToLowerInvariant() switch
    {
        "bash" or "shell" => "Terminal",
        "edit" or "write" or "multiedit" => "Edit",
        "websearch" or "webfetch" => "Web",
        "skill" => "Skill",
        _ => "Other"
    };

    private static DateTimeOffset? ReadTimestamp(JsonElement value, out bool hasRecordedTime)
    {
        foreach (var name in new[] { "timestamp", "updatedAt", "updated_at", "createdAt", "created_at" })
        {
            var text = ReadString(value, name);
            if (!DateTimeOffset.TryParse(text, out var parsed)) continue;
            hasRecordedTime = text!.Contains(':');
            return parsed;
        }
        hasRecordedTime = false;
        return null;
    }

    private static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static long ReadTokenCount(JsonElement usage, string name)
    {
        if (!usage.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) && count >= 0) return count;
        throw new JsonException($"Invalid token count in {name}.");
    }

    private static long ReadLong(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number
        && property.TryGetInt64(out var result)
            ? result
            : 0;

    private static double? ReadDouble(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number
        && property.TryGetDouble(out var result)
            ? result
            : null;

    private static bool ReadBoolean(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static LocalUsageSnapshot Empty(string diagnostic)
    {
        var empty = DashboardSnapshot.Empty(AgentRuntime.ClaudeCode, diagnostic);
        return new LocalUsageSnapshot(
            null, null, null, empty.Tokens, empty.Tasks, empty.DailyUsage, empty.Projects,
            empty.Tools, empty.Skills, empty.Sources, empty.Models, empty.Goals,
            empty.TaskLifecycle, empty.IndexStatus, empty.Diagnostics);
    }
}
