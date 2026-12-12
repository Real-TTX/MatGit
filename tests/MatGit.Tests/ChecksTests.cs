using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using MatGit.Services.Hooks;

namespace MatGit.Tests;

/// <summary>
/// Checks and branch rules: patterns and what rules add up to, states and what they add up to, the hosts of webhooks (no database); git's <c>pre-receive</c> of MatGit
/// against real git (no database: the rules come in the variable, as the app passes them); the business layer on a real database: a branch that takes changes only
/// through pull requests, a branch that is kept, a merge held until its required check is a success.
/// </summary>
public sealed class ChecksTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public void Patterns_match_branches_as_the_hook_does()
    {
        Assert.True(BranchRules.IsPattern("main"));
        Assert.True(BranchRules.IsPattern("release/*"));
        Assert.True(BranchRules.IsPattern("*"));
        Assert.False(BranchRules.IsPattern(""));
        Assert.False(BranchRules.IsPattern("a**"));
        Assert.False(BranchRules.IsPattern("bad name"));
        Assert.False(BranchRules.IsPattern("rel?ase"));
        Assert.False(BranchRules.IsPattern("[ab]"));
        Assert.True(BranchRules.IsPattern("$(id)")); // a name git allows; the hook only matches it, it never runs it

        Assert.True(BranchRules.Matches("main", "main"));
        Assert.False(BranchRules.Matches("main", "main2"));
        Assert.True(BranchRules.Matches("release/*", "release/1.0"));
        Assert.True(BranchRules.Matches("release/*", "release/1/hotfix"));
        Assert.False(BranchRules.Matches("release/*", "releases/1"));
        Assert.True(BranchRules.Matches("*", "anything/at/all"));
        Assert.False(BranchRules.Matches("v1.0", "v1x0"));

        var rules = new List<BranchRuleView>
        {
            new(1, "main", true, false, false, ["ci/build"], DateTime.UtcNow),
            new(2, "*", false, true, false, ["lint"], DateTime.UtcNow),
            new(3, "release/*", false, false, true, [], DateTime.UtcNow),
        };
        var main = BranchRules.For(rules, "main");
        Assert.True(main.BlockForcePush && main.BlockDeletion && !main.RequirePullRequest);
        Assert.Equal(["ci/build", "lint"], main.RequiredChecks);
        Assert.True(BranchRules.For(rules, "release/2").RequirePullRequest);
        Assert.False(BranchRules.For([], "main").Any);

        Assert.Equal("f main\nd *\np release/*\n", BranchRules.HookRules(rules));
        Assert.Null(BranchRules.HookRules([new(4, "main", false, false, false, ["ci"], DateTime.UtcNow)]));
        Assert.Equal(["a", "b c"], BranchRules.ParseChecks(" a \r\n\nb c\na\n"));
    }

    [Fact]
    public void Check_sources_own_checks_by_name_or_pattern()
    {
        Assert.True(CheckSources.Matches("ci/build", "ci/build"));
        Assert.False(CheckSources.Matches("ci/build", "CI/build"));
        Assert.False(CheckSources.Matches("ci/build", "ci/build2"));
        Assert.True(CheckSources.Matches("ci/*", "ci/build"));
        Assert.True(CheckSources.Matches("ci/*", "ci/"));
        Assert.False(CheckSources.Matches("ci/*", "cd/build"));
        Assert.True(CheckSources.Matches("*/test", "unit/test"));
        Assert.True(CheckSources.Matches("a*b*c", "abc"));
        Assert.True(CheckSources.Matches("a*b*c", "a-b-b-c"));
        Assert.False(CheckSources.Matches("a*b*c", "a-c"));
        Assert.False(CheckSources.Matches("ab*ba", "aba"));
        Assert.True(CheckSources.Matches("*", "anything"));
        Assert.False(CheckSources.IsPattern(" \u0001"));

        // a check nobody owns counts whoever reported it; an owned one only from its owner
        List<CheckClaim> claims = [new(1, "Runner", ["ci/*"]), new(2, "Lint app", ["lint", "ci/lint"])];
        Assert.True(CheckSources.Counts(claims, "docs", null));
        Assert.True(CheckSources.Counts(claims, "docs", 2));
        Assert.False(CheckSources.Counts(claims, "ci/build", null));
        Assert.False(CheckSources.Counts(claims, "ci/build", 2));
        Assert.True(CheckSources.Counts(claims, "ci/build", 1));
        Assert.True(CheckSources.Counts(claims, "ci/lint", 1));
        Assert.True(CheckSources.Counts(claims, "ci/lint", 2));
        Assert.False(CheckSources.Counts(claims, "lint", 1));
        Assert.False(CheckSources.Counts(claims, "ci/build", 99)); // a source deleted since
    }

    [Fact]
    public void States_add_up_to_the_worst()
    {
        Assert.Null(CommitStatuses.Worst([]));
        Assert.Equal(CommitState.Success, CommitStatuses.Worst([CommitState.Success, CommitState.Success]));
        Assert.Equal(CommitState.Pending, CommitStatuses.Worst([CommitState.Success, CommitState.Pending]));
        Assert.Equal(CommitState.Failure, CommitStatuses.Worst([CommitState.Pending, CommitState.Failure, CommitState.Warning]));
        Assert.Equal(CommitState.Error, CommitStatuses.Worst([CommitState.Failure, CommitState.Error]));
        foreach (var state in Enum.GetValues<CommitState>())
        {
            Assert.Equal(state, CommitStatuses.Parse(CommitStatuses.Name(state)));
        }

        Assert.Equal(CommitState.Success, CommitStatuses.Parse(" SUCCESS "));
        Assert.Null(CommitStatuses.Parse("passed"));
        Assert.Equal(["status"], Webhooks.EventNames(WebhookEvents.Status));
    }

    [Fact]
    public void Webhooks_reach_the_listed_hosts_of_the_local_network_only()
    {
        Assert.Equal(["jenkins", "ci.home.lan", "10.0.0.5", "::1"], Webhooks.ParseHosts("Jenkins\nci.home.lan, 10.0.0.5  [::1]\njenkins"));
        Assert.True(Webhooks.IsHost("jenkins"));
        Assert.True(Webhooks.IsHost("10.0.0.5"));
        Assert.False(Webhooks.IsHost("http://jenkins"));
        Assert.False(Webhooks.IsHost("jenkins:8080"));
        Assert.True(Webhooks.IsListedHost("jenkins\n10.0.0.5", "http://Jenkins:8080/hook?token=1"));
        Assert.True(Webhooks.IsListedHost("10.0.0.5", "https://10.0.0.5/hook"));
        Assert.False(Webhooks.IsListedHost("jenkins", "http://jenkins.evil.example/hook"));
        Assert.False(Webhooks.IsListedHost(null, "http://jenkins/hook"));
    }

    [Fact]
    public async Task The_hook_refuses_what_the_rules_forbid()
    {
        await using var source = await GitTestRepo.CreateAsync();
        await using var target = await GitTestRepo.CreateAsync();
        var hooks = Path.Combine(target.Root, "hooks");
        GitHooks.Write(hooks);
        Assert.StartsWith("#!/bin/sh\n", await File.ReadAllTextAsync(Path.Combine(hooks, "pre-receive")));

        await source.CommitAsync("main", "First", ("a.txt", "1"));
        await source.CommitAsync("release/1", "A release", ("r.txt", "1"));
        await source.CommitAsync("feature", "A feature", ("f.txt", "1"));
        Assert.Equal(0, (await PushAsync(null, "main", "release/1", "feature")).ExitCode);

        const string rules = "fd main\nd release/*\np release/*\n";

        // a push that only adds commits passes; a new branch nothing protects too
        var second = await source.CommitAsync("main", "Second", ("a.txt", "2"));
        Assert.Equal(0, (await PushAsync(rules, "main", "feature:topic")).ExitCode);

        // a force push of a protected branch is refused (and with it the whole push); one of an unprotected branch passes
        var rewritten = await source.CommitAsync("rewrite", "Another history", ("b.txt", "x"));
        var forced = await PushAsync(rules, "+rewrite:main");
        Assert.NotEqual(0, forced.ExitCode);
        Assert.Contains("main is protected: a force push is not allowed", forced.Error);
        Assert.Equal(second, await GitReader.ResolveAsync(target.Dir, "refs/heads/main", None));
        Assert.Equal(0, (await PushAsync(rules, "+rewrite:feature")).ExitCode);
        Assert.Equal(rewritten, await GitReader.ResolveAsync(target.Dir, "refs/heads/feature", None));

        // a kept branch is not deleted; a branch that takes pull requests only takes no push once it is there, but it may be made
        var deleted = await PushAsync(rules, ":release/1");
        Assert.Contains("release/1 is protected: it may not be deleted", deleted.Error);
        Assert.NotNull(await GitReader.ResolveAsync(target.Dir, "refs/heads/release/1", None));
        var pushed = await PushAsync(rules, "+main:release/1");
        Assert.Contains("release/1 takes changes only through a pull request", pushed.Error);
        Assert.NotEqual(second, await GitReader.ResolveAsync(target.Dir, "refs/heads/release/1", None));
        Assert.Equal(0, (await PushAsync(rules, "main:release/2")).ExitCode);
        Assert.Equal(second, await GitReader.ResolveAsync(target.Dir, "refs/heads/release/2", None));

        // a push of several refs where one breaks a rule changes none of them
        var mixed = await PushAsync(rules, "main:fresh", "+rewrite:main");
        Assert.NotEqual(0, mixed.ExitCode);
        Assert.Null(await GitReader.ResolveAsync(target.Dir, "refs/heads/fresh", None));

        // tags are not branches: the rules leave them alone
        Assert.Equal(0, (await PushAsync("fdp *\n", "main:refs/tags/v1")).ExitCode);

        // receive-pack runs as the server runs it (git -c core.hooksPath=… receive-pack: a local push does not pass the -c of the client on), with the rules in
        // its environment
        async Task<GitResult> PushAsync(string? hookRules, params string[] refspecs)
        {
            var env = new Dictionary<string, string?> { [GitHooks.RulesVariable] = hookRules };
            var receivePack = $"--receive-pack=git -c core.hooksPath={hooks.Replace('\\', '/')} receive-pack";
            return await GitCli.RunAsync(source.Dir, ["push", "--porcelain", receivePack, target.Dir, .. refspecs], None, env: env);
        }
    }

    [DbFact]
    public async Task Rules_keep_branches_and_hold_a_merge_until_its_checks_pass()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var (created, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "notes", string.Empty, false, true, string.Empty, "main"));
        var repo = created!;

        // what a rule may be
        var (bad, badErrors) = await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("a b", true, true, false, null));
        Assert.Null(bad);
        Assert.Contains(badErrors, e => e.Field == nameof(BranchRuleInput.Pattern));
        Assert.Contains((await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("main", false, false, false, " \n"))).Errors,
            e => e.Field == nameof(BranchRuleInput.BlockForcePush));
        var asBob = await Repositories.GetAsync(t.Context, bob, repo.Id);
        Assert.NotNull(asBob);
        Assert.Null((await BranchRules.SaveAsync(t.Context, bob, asBob, null, new BranchRuleInput("main", true, true, false, null))).Id);
        Assert.Null(await BranchRules.ListAsync(t.Context, asBob));

        var (rule, ruleErrors) = await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput(" main ", true, true, true, "ci/build\nci/build"));
        Assert.Empty(ruleErrors);
        Assert.NotNull(rule);
        Assert.Contains((await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("main", true, false, false, null))).Errors,
            e => e.Field == nameof(BranchRuleInput.Pattern));
        Assert.Equal("fdp main\n", await BranchRules.HookRulesAsync(t.Db, repo.Id));
        Assert.Equal(["ci/build"], (await BranchRules.ForBranchAsync(t.Db, repo.Id, "main")).RequiredChecks);

        // the browser commits to main no more, and makes no branch a rule keeps for pull requests; a new branch is the way
        var (_, _, direct) = await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "idea.md", "# Idea\n", "Add an idea", string.Empty), None);
        Assert.Contains(direct, e => e.Field == "Target");
        var (branch, _, errors) = await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "idea.md", "# Idea\n", "Add an idea", "idea"), None);
        Assert.Empty(errors);
        Assert.Equal("idea", branch);

        // a branch a rule keeps for pull requests may be made in the browser, and then takes no more commits there
        Assert.Empty((await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("release/*", false, false, true, null))).Errors);
        Assert.Empty((await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "r.md", "r\n", "Release", "release/2"), None)).Errors);
        Assert.Contains((await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("release/2", null, "s.md", "s\n", "More", string.Empty), None)).Errors,
            e => e.Field == "Target");

        // a kept branch is not deleted in the browser
        Assert.Empty((await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("keep*", false, true, false, null))).Errors);
        Assert.Empty((await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "k.md", "k\n", "Keep", "keep-me"), None)).Errors);
        Assert.NotNull(await CodeBrowser.DeleteBranchAsync(t.Context, ada, repo.Id, "keep-me", None));
        Assert.NotNull(await GitReader.ResolveAsync(t.Context.PathOf(repo.Id), "refs/heads/keep-me", None));

        // the pull request waits for its required check
        repo = (await Repositories.GetAsync(t.Context, ada, repo.Id))!;
        var (number, prErrors) = await PullRequests.CreateAsync(t.Context, ada, repo, "main", "idea", new IssueInput("An idea", string.Empty, string.Empty, []), None);
        Assert.Empty(prErrors);
        var pull = (await PullRequests.GetAsync(t.Context, ada, repo, number!.Value, None))!;
        var merge = await PullRequests.MergeabilityAsync(t.Context, repo, pull, None);
        Assert.True(merge.CanMerge);
        Assert.False(merge.ChecksPassed);
        Assert.Equal(["ci/build"], merge.Gate!.Missing);
        Assert.NotNull(await PullRequests.MergeAsync(t.Context, ada, repo, number.Value, MergeStyle.Merge, string.Empty, false, None));

        // a report of the check: who may write reports it, at the head of the pull request; a failure holds the merge, a success lets it go
        Assert.Null((await CommitStatuses.CreateAsync(t.Context, bob, asBob, pull.HeadCommit!, new StatusInput("success", null, null, "ci/build"))).Status);
        var (failed, failErrors) = await CommitStatuses.CreateAsync(t.Context, ada, repo, pull.HeadCommit!, new StatusInput("failure", "https://ci.example.com/1", "Red", "ci/build"));
        Assert.Empty(failErrors);
        Assert.Equal(CommitState.Failure, failed!.State);
        Assert.NotNull(await PullRequests.MergeAsync(t.Context, ada, repo, number.Value, MergeStyle.Merge, string.Empty, false, None));
        Assert.Contains((await CommitStatuses.CreateAsync(t.Context, ada, repo, pull.HeadCommit!, new StatusInput("passed", null, null, "ci/build"))).Errors,
            e => e.Field == nameof(StatusInput.State));
        Assert.Contains((await CommitStatuses.CreateAsync(t.Context, ada, repo, pull.HeadCommit!, new StatusInput("success", "javascript:alert(1)", null, "ci/build"))).Errors,
            e => e.Field == nameof(StatusInput.TargetUrl));
        Assert.Empty((await CommitStatuses.CreateAsync(t.Context, ada, repo, pull.HeadCommit!, new StatusInput("success", null, null, "ci/build"))).Errors);
        Assert.Empty((await CommitStatuses.CreateAsync(t.Context, ada, repo, pull.HeadCommit!, new StatusInput("pending", null, null, "ci/extra"))).Errors);

        var combined = await CommitStatuses.CombinedAsync(t.Context, repo, pull.HeadCommit!);
        Assert.Equal(CommitState.Pending, combined.State);
        Assert.Equal(["ci/build", "ci/extra"], combined.Statuses.Select(s => s.Context));
        Assert.Equal(CommitState.Pending, (await CommitStatuses.StatesAsync(t.Db, repo.Id, [pull.HeadCommit!]))[pull.HeadCommit!]);
        Assert.True((await PullRequests.MergeabilityAsync(t.Context, repo, pull, None)).ChecksPassed);
        Assert.Null(await PullRequests.MergeAsync(t.Context, ada, repo, number.Value, MergeStyle.Merge, string.Empty, false, None));
    }

    [DbFact]
    public async Task A_check_bound_to_a_source_is_set_only_by_it_and_counts_only_from_it()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var (created, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "engine", string.Empty, false, true, string.Empty, "main"));
        var repo = created!;
        Assert.Null(await Collaborators.SetAsync(t.Context, ada, repo.Id, "bob", AccessLevel.Write, None));
        var asBob = (await Repositories.GetAsync(t.Context, bob, repo.Id))!;
        Assert.True(asBob.CanWrite);
        Assert.Empty((await BranchRules.SaveAsync(t.Context, ada, repo, null, new BranchRuleInput("main", true, true, true, "ci/build"))).Errors);
        Assert.Empty((await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "a.md", "a\n", "A", "topic"), None)).Errors);
        repo = (await Repositories.GetAsync(t.Context, ada, repo.Id))!;
        var (number, _) = await PullRequests.CreateAsync(t.Context, ada, repo, "main", "topic", new IssueInput("Topic", string.Empty, string.Empty, []), None);
        var pull = (await PullRequests.GetAsync(t.Context, ada, repo, number!.Value, None))!;
        var head = pull.HeadCommit!;

        // before any source a writer sets the check to green by hand: that is what a source ends
        Assert.Empty((await CommitStatuses.CreateAsync(t.Context, bob, asBob, head, new StatusInput("success", null, null, "ci/build"))).Errors);
        Assert.True((await PullRequests.MergeabilityAsync(t.Context, repo, pull, None)).ChecksPassed);

        // only administrators register sources; a name, one or more checks
        Assert.Null(await CheckSources.ListAsync(t.Context, asBob));
        Assert.Null((await CheckSources.CreateAsync(t.Context, bob, asBob, new CheckSourceInput("Runner", "ci/*"))).Source);
        Assert.Contains((await CheckSources.CreateAsync(t.Context, ada, repo, new CheckSourceInput("Runner", " \n"))).Errors, e => e.Field == nameof(CheckSourceInput.Contexts));
        var (runner, errors) = await CheckSources.CreateAsync(t.Context, ada, repo, new CheckSourceInput(" Runner ", "ci/*\nci/*"));
        Assert.Empty(errors);
        Assert.StartsWith(CheckSources.Prefix, runner!.Secret);
        Assert.Contains((await CheckSources.CreateAsync(t.Context, ada, repo, new CheckSourceInput("Runner", "x"))).Errors, e => e.Field == nameof(CheckSourceInput.Name));
        var listed = Assert.Single((await CheckSources.ListAsync(t.Context, repo))!);
        Assert.Equal(["ci/*"], listed.Contexts);
        Assert.Equal(runner.Secret[..10], listed.SecretPrefix);

        // the hand-set green no longer counts, and the writer can no longer set it
        Assert.False((await PullRequests.MergeabilityAsync(t.Context, repo, pull, None)).ChecksPassed);
        Assert.NotNull(await PullRequests.MergeAsync(t.Context, ada, repo, number.Value, MergeStyle.Merge, string.Empty, false, None));
        Assert.Empty((await CommitStatuses.CombinedAsync(t.Context, repo, head)).Statuses);
        var (refused, refusedErrors) = await CommitStatuses.CreateAsync(t.Context, bob, asBob, head, new StatusInput("success", null, null, "ci/build"));
        Assert.Null(refused);
        Assert.Contains(refusedErrors, e => e.Field.Length == 0);
        Assert.Null((await CommitStatuses.CreateAsync(t.Context, ada, repo, head, new StatusInput("success", null, null, "ci/build"))).Status);
        // a check no source owns is still a writer's
        Assert.Empty((await CommitStatuses.CreateAsync(t.Context, bob, asBob, head, new StatusInput("success", null, null, "docs"))).Errors);

        // the source: its secret names it, it reports only what it owns and only in its repository
        Assert.Null(await CheckSources.AuthenticateAsync(t.Db, "mgc_nothing"));
        Assert.Null(await CheckSources.AuthenticateAsync(t.Db, "mgt_" + runner.Secret[4..]));
        var caller = (await CheckSources.AuthenticateAsync(t.Db, runner.Secret))!;
        Assert.Equal(repo.Id, caller.RepositoryId);
        Assert.Null((await CommitStatuses.CreateAsSourceAsync(t.Context, caller, repo, head, new StatusInput("success", null, null, "docs"))).Status);
        var (other, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "other", string.Empty, false, true, string.Empty, "main"));
        Assert.Null((await CommitStatuses.CreateAsSourceAsync(t.Context, caller, other!, "main", new StatusInput("success", null, null, "ci/build"))).Status);
        var (failed, _) = await CommitStatuses.CreateAsSourceAsync(t.Context, caller, repo, head, new StatusInput("failure", null, null, "ci/build"));
        Assert.Equal(runner.Id, failed!.SourceId);
        Assert.Null(failed.CreatorId);
        Assert.False((await PullRequests.MergeabilityAsync(t.Context, repo, pull, None)).ChecksPassed);
        var (passed, _) = await CommitStatuses.CreateAsSourceAsync(t.Context, caller, repo, head, new StatusInput("success", null, null, "ci/build"));
        Assert.NotNull(passed);
        var shown = await CommitStatuses.CombinedAsync(t.Context, repo, head);
        Assert.Equal("Runner", shown.Statuses.Single(s => s.Context == "ci/build").SourceName);
        Assert.Equal(CommitState.Success, (await CommitStatuses.StatesAsync(t.Db, repo.Id, [head]))[head]);
        Assert.True((await PullRequests.MergeabilityAsync(t.Context, repo, pull, None)).ChecksPassed);

        // a deleted source: its token ends, its reports no longer count, and the check is a writer's again
        Assert.Null(await CheckSources.DeleteAsync(t.Context, bob, asBob, runner.Id));
        Assert.Equal("Runner", await CheckSources.DeleteAsync(t.Context, ada, repo, runner.Id));
        Assert.Null(await CheckSources.AuthenticateAsync(t.Db, runner.Secret));
        Assert.Equal(CommitState.Success, (await CommitStatuses.CombinedAsync(t.Context, repo, head)).State);
        Assert.Null((await CommitStatuses.CombinedAsync(t.Context, repo, head)).Statuses.Single(s => s.Context == "ci/build").SourceId);
        Assert.Null(await PullRequests.MergeAsync(t.Context, ada, repo, number.Value, MergeStyle.Merge, string.Empty, false, None));
    }
}
