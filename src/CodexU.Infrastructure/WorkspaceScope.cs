namespace CodexU.Infrastructure;

internal static class WorkspaceScope
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(NormalizeStoredPath(value.Trim())));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // Stored paths are already absolute. Older index and history versions can retain device prefixes.
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(path))]
    public static string? NormalizeStoredPath(string? path) =>
        path is not null && OperatingSystem.IsWindows() ? LocalPathIdentity.NormalizeWindowsDevicePath(path) : path;

    public static bool Contains(string? workspace, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(workspace)) return true;
        var root = Normalize(workspace);
        var path = Normalize(candidate);
        if (root is null || path is null) return false;
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return string.Equals(root, path, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
