namespace CodexU.Core;

/// <summary>
/// Maps a T3 Code worktree checkout back to the project it was created from.
///
/// T3 Code runs delegated agents in <c>.t3\worktrees\&lt;project&gt;\&lt;id&gt;</c>. Usage recorded
/// there belongs to the project, yet a path-keyed ranking shows each checkout as its own
/// row, and the rows outlive the checkouts once those are removed.
/// </summary>
public static class WorktreeProjects
{
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>
    /// Builds a resolver over one set of project paths. A worktree resolves to the path
    /// <paramref name="mainRepositoryOf"/> reports for it; a checkout that no longer
    /// exists resolves to the one known project carrying the worktree's project name.
    /// Anything else, including a name shared by several projects, is returned unchanged:
    /// a separate row is better than usage merged into the wrong project.
    /// </summary>
    public static Func<string?, string?> Resolver(
        IEnumerable<string?> knownPaths,
        Func<string, string?>? mainRepositoryOf = null)
    {
        var byName = knownPaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && !TryParse(path, out _, out _, out _))
            .Select(path => path!.Trim().TrimEnd(Separators))
            .Where(path => path.Length > 0)
            .GroupBy(LeafName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var roots = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        return path =>
        {
            if (!TryParse(path, out var root, out var project, out var relative)) return path;
            if (!roots.TryGetValue(root, out var main))
            {
                main = mainRepositoryOf?.Invoke(root)?.TrimEnd(Separators);
                if (string.IsNullOrWhiteSpace(main))
                    main = byName.TryGetValue(project, out var named) && named.Length == 1 ? named[0] : null;
                roots[root] = main;
            }

            if (main is null) return path;
            if (relative.Length == 0) return main;
            var separator = main.Contains('/') && !main.Contains('\\') ? '/' : '\\';
            return main + separator + string.Join(separator, relative);
        };
    }

    /// <summary>Whether the path lies inside a T3 Code worktree checkout.</summary>
    public static bool IsWorktree(string? path) => TryParse(path, out _, out _, out _);

    private static bool TryParse(string? path, out string root, out string project, out string[] relative)
    {
        root = project = string.Empty;
        relative = [];
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim();
        var segments = trimmed.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index + 3 < segments.Length; index++)
        {
            if (!segments[index].Equals(".t3", StringComparison.OrdinalIgnoreCase)
                || !segments[index + 1].Equals("worktrees", StringComparison.OrdinalIgnoreCase)) continue;
            project = segments[index + 2];
            relative = segments[(index + 4)..];
            // Keep the original prefix (drive, UNC or leading slash) rather than re-joining it.
            var rootEnd = 0;
            for (var segment = 0; segment <= index + 3; segment++)
            {
                rootEnd = trimmed.IndexOf(segments[segment], rootEnd, StringComparison.Ordinal) + segments[segment].Length;
            }

            root = trimmed[..rootEnd];
            return true;
        }

        return false;
    }

    private static string LeafName(string path)
    {
        var index = path.LastIndexOfAny(Separators);
        return index < 0 ? path : path[(index + 1)..];
    }
}
