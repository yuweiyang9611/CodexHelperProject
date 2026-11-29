namespace CodexU.Infrastructure;

internal static class GitWorktrees
{
    private const int MaximumPointerBytes = 4096;
    private static readonly string[] WorktreeMarkers = ["/.git/worktrees/", "\\.git\\worktrees\\"];

    /// <summary>
    /// The repository a linked worktree was created from, read from the <c>.git</c>
    /// pointer file git writes in every linked worktree
    /// (<c>gitdir: &lt;repository&gt;/.git/worktrees/&lt;name&gt;</c>). Null when the checkout is
    /// gone, is a full clone, or the pointer cannot be read.
    /// </summary>
    public static string? MainRepositoryOf(string worktreeRoot)
    {
        try
        {
            var pointer = new FileInfo(Path.Combine(worktreeRoot, ".git"));
            if (!pointer.Exists || pointer.Length > MaximumPointerBytes) return null;
            foreach (var line in File.ReadLines(pointer.FullName))
            {
                if (!line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase)) continue;
                var gitDirectory = line["gitdir:".Length..].Trim();
                foreach (var marker in WorktreeMarkers)
                {
                    var index = gitDirectory.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (index > 0) return WorkspaceScope.Normalize(gitDirectory[..index]);
                }

                return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            // An unreadable pointer only means this checkout is matched by project name instead.
        }

        return null;
    }
}
