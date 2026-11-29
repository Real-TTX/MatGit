using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Tests;

/// <summary>The business layer of repositories, issues and pull requests on a real database and real git: who sees what, forks, files in the browser, a merge.</summary>
public sealed class RepositoryTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [DbFact]
    public async Task A_private_repository_is_not_there_for_others_until_they_get_access()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bobUser = await t.AddUserAsync("Bob");
        var bob = await t.ActorAsync(bobUser);

        var (repo, errors) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "engine", "The engine", true, true, "dotnet", "main"));
        Assert.Empty(errors);
        Assert.NotNull(repo);
        Assert.False(repo.IsEmpty);
        Assert.True(t.Context.Store.Exists(repo.Id));

        Assert.Null(await Repositories.FindAsync(t.Context, bob, "ada", "engine"));
        Assert.Null(await Repositories.FindAsync(t.Context, Actor.Anonymous, "ada", "engine"));
        Assert.Equal(0, (await Repositories.ListAsync(t.Context, bob, new RepoCriteria(null, null, null, "name", false, 1, 25))).Total);

        Assert.Null(await Collaborators.SetAsync(t.Context, ada, repo.Id, "bob", AccessLevel.Read));
        var seen = await Repositories.FindAsync(t.Context, bob, "ada", "Engine.git");
        Assert.NotNull(seen);
        Assert.Equal(AccessLevel.Read, seen.Access);
        Assert.False(seen.CanWrite);

        // a token that only reads never writes
        Assert.Null(await Collaborators.SetAsync(t.Context, ada, repo.Id, "bob", AccessLevel.Write));
        Assert.True((await Repositories.FindAsync(t.Context, bob, "ada", "engine"))!.CanWrite);
        Assert.False((await Repositories.FindAsync(t.Context, bob with { ReadOnly = true }, "ada", "engine"))!.CanWrite);

        var folder = await CodeBrowser.ResolveAsync(t.Context, seen, null, None);
        Assert.NotNull(folder);
        var entries = await GitReader.TreeAsync(t.Context.PathOf(repo.Id), folder.Commit, string.Empty, None);
        Assert.Equal([".gitignore", "README.md"], entries!.Select(e => e.Name));
    }

    [DbFact]
    public async Task An_organization_gives_its_members_their_level_in_all_its_repositories()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));

        var (orgId, _, _) = await Organizations.SaveAsync(t.Db, ada, null, new OrganizationInput("team", "The team", string.Empty, string.Empty, string.Empty, OwnerVisibility.Private));
        Assert.NotNull(orgId);
        Assert.Null(await Owners.FindAsync(t.Db, bob, "team"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(orgId.Value, "site", string.Empty, false, true, string.Empty, "main"));
        Assert.NotNull(repo);

        // a public repository of a private organization is private to the world
        Assert.Null(await Repositories.FindAsync(t.Context, Actor.Anonymous, "team", "site"));
        Assert.Null(await Organizations.SetMemberAsync(t.Db, ada, orgId.Value, "bob", AccessLevel.Write));
        Assert.True((await Repositories.FindAsync(t.Context, bob, "team", "site"))!.CanWrite);
        Assert.Contains(await Permissions.RepositoryOwnersAsync(t.Db, bob), o => o.Id == orgId);

        // the last administrator stays
        Assert.NotNull(await Organizations.RemoveMemberAsync(t.Db, ada, orgId.Value, ada.UserId!.Value));
        Assert.NotNull(await Organizations.SetMemberAsync(t.Db, bob, orgId.Value, "ada", AccessLevel.Read));
    }

    [DbFact]
    public async Task A_change_on_a_new_branch_becomes_a_pull_request_that_merges()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "notes", string.Empty, false, true, string.Empty, "main"));
        Assert.NotNull(repo);

        var (branch, path, errors) = await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "docs/idea.md", "# An idea\n", "Add an idea", "idea"), None);
        Assert.Empty(errors);
        Assert.Equal(("idea", "docs/idea.md"), (branch, path));

        repo = (await Repositories.GetAsync(t.Context, ada, repo.Id))!;
        var (number, prErrors) = await PullRequests.CreateAsync(t.Context, ada, repo, "main", "idea", new IssueInput("An idea", "Please merge", string.Empty, []), None);
        Assert.Empty(prErrors);
        Assert.Equal(1, number);
        repo = (await Repositories.GetAsync(t.Context, ada, repo.Id))!;
        Assert.Equal(1, repo.OpenPulls);

        var pull = await PullRequests.GetAsync(t.Context, ada, repo, 1, None);
        Assert.NotNull(pull);
        var merge = await PullRequests.MergeabilityAsync(t.Context, repo, pull, None);
        Assert.True(merge.CanMerge);
        Assert.True(merge.FastForward);
        Assert.Single(await PullRequests.CommitsAsync(t.Context, repo, pull, None));
        Assert.Single((await PullRequests.DiffAsync(t.Context, repo, pull, None)).Files);

        Assert.Null(await PullRequests.MergeAsync(t.Context, ada, repo, 1, MergeStyle.Merge, string.Empty, deleteBranch: true, None));
        var merged = await PullRequests.GetAsync(t.Context, ada, repo, 1, None);
        Assert.True(merged!.IsMerged);
        Assert.True(merged.Issue.IsClosed);
        var dir = t.Context.PathOf(repo.Id);
        Assert.NotNull(await GitReader.EntryAsync(dir, "main", "docs/idea.md", None));
        Assert.Null(await GitReader.ResolveAsync(dir, "refs/heads/idea", None));
        Assert.Equal(0, (await Repositories.GetAsync(t.Context, ada, repo.Id))!.OpenPulls);
    }

    [DbFact]
    public async Task Issues_are_numbered_commented_and_closed_by_who_may()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var carol = await t.ActorAsync(await t.AddUserAsync("Carol"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "public", string.Empty, false, false, string.Empty, "main"));
        var seenByBob = (await Repositories.FindAsync(t.Context, bob, "ada", "public"))!;

        var (first, _) = await Issues.CreateAsync(t.Context, bob, seenByBob, new IssueInput("It breaks", "Steps …", "carol", []));
        Assert.Equal(1, first);
        var issue = (await Issues.GetAsync(t.Context, bob, seenByBob, 1))!.Value.Issue;
        Assert.Null(issue.AssigneeId);
        Assert.True(issue.CanChangeState);

        Assert.True((await Issues.CommentAsync(t.Context, carol, (await Repositories.FindAsync(t.Context, carol, "ada", "public"))!, 1, "Same here", null)).Ok);
        Assert.NotNull(await Issues.SetStateAsync(t.Context, carol, (await Repositories.FindAsync(t.Context, carol, "ada", "public"))!, 1, true));
        Assert.Null(await Issues.SetStateAsync(t.Context, bob, seenByBob, 1, true));

        var (second, _) = await Issues.CreateAsync(t.Context, ada, repo!, new IssueInput("Second", string.Empty, "bob", []));
        Assert.Equal(2, second);
        var list = await Issues.ListAsync(t.Context, ada, repo!, new IssueCriteria(null, "all", null, null, null, "created", true, 1, 25, false));
        Assert.Equal((2, 1, 1), (list.Total, list.Open, list.Closed));
        Assert.Equal("bob", list.Items.Single(i => i.Number == 2).AssigneeName);
    }

    [DbFact]
    public async Task A_fork_copies_the_branches_and_deleting_removes_the_files()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "lib", string.Empty, false, true, string.Empty, "main"));

        var (fork, errors) = await Repositories.ForkAsync(t.Context, bob, repo!.Id, bob.OwnerId!.Value, "lib");
        Assert.Empty(errors);
        Assert.Equal("ada/lib", fork!.ForkOfName);
        Assert.Equal(1, (await Repositories.GetAsync(t.Context, ada, repo.Id))!.Forks);
        var options = await PullRequests.HeadOptionsAsync(t.Context, ada, repo);
        Assert.Contains(options, o => o.Spec == "bob:main");

        Assert.False(await Repositories.DeleteAsync(t.Context, bob, repo.Id));
        Assert.True(await Repositories.DeleteAsync(t.Context, ada, repo.Id));
        Assert.False(t.Context.Store.Exists(repo.Id));
        Assert.Null((await t.Db.Repositories.AsNoTracking().FirstAsync(r => r.Id == fork.Id)).ForkOfId);
    }
}
