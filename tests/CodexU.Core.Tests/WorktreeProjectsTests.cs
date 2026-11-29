using CodexU.Core;

namespace CodexU.Core.Tests;

public sealed class WorktreeProjectsTests
{
    private const string Main = @"D:\Workspace\App";
    private const string Worktree = @"C:\Users\demo\.t3\worktrees\App\t3-1234";

    [Theory]
    [InlineData(Worktree, Main)]
    [InlineData(Worktree + @"\", Main)]
    [InlineData(Worktree + @"\src\web", Main + @"\src\web")]
    [InlineData(@"c:/users/demo/.T3/Worktrees/app/t3-9", Main)]
    public void RemovedWorktreeResolvesToTheOneProjectWithItsName(string path, string expected)
    {
        var resolve = WorktreeProjects.Resolver([Main, @"D:\Workspace\Other", path]);

        Assert.Equal(expected, resolve(path));
    }

    [Fact]
    public void AmbiguousOrUnknownProjectNamesAreLeftAlone()
    {
        var ambiguous = WorktreeProjects.Resolver([Main, @"E:\Archive\App", Worktree]);
        var unknown = WorktreeProjects.Resolver([@"D:\Workspace\Other", Worktree]);
        // Another checkout of the same project is not evidence of where the project lives.
        var onlyWorktrees = WorktreeProjects.Resolver([Worktree, @"C:\Users\demo\.t3\worktrees\App\t3-5678"]);

        Assert.Same(Worktree, ambiguous(Worktree));
        Assert.Same(Worktree, unknown(Worktree));
        Assert.Same(Worktree, onlyWorktrees(Worktree));
    }

    [Fact]
    public void RepositoryReportedForAnExistingCheckoutWinsOverTheName()
    {
        var probed = new List<string>();
        var resolve = WorktreeProjects.Resolver([Main, @"E:\Archive\App", Worktree], root =>
        {
            probed.Add(root);
            return @"E:\Archive\App\";
        });

        Assert.Equal(@"E:\Archive\App", resolve(Worktree));
        Assert.Equal(@"E:\Archive\App\docs", resolve(Worktree + @"\docs"));
        Assert.Equal([Worktree], probed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(Main)]
    [InlineData(@"C:\Users\demo\.t3\worktrees\App")]
    [InlineData(@"C:\Users\demo\.t3\userdata\App\t3-1")]
    public void OtherPathsAreReturnedUnchanged(string? path)
    {
        var resolve = WorktreeProjects.Resolver([Main], _ => @"E:\Wrong");

        Assert.Same(path, resolve(path));
        Assert.False(WorktreeProjects.IsWorktree(path));
    }
}
