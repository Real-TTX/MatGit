using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Tests;

/// <summary>What the lists show at a glance: the languages of a repository, the grouped activity, what waits for a person, avatars and tiles.</summary>
public sealed class GlanceTests
{
    [Fact]
    public void Languages_are_the_shares_of_the_code_without_foreign_code_and_data()
    {
        var shares = LanguageStats.Of([("src/A.cs", 750), ("web/app.ts", 250), ("node_modules/x/index.js", 90_000), ("web/lib.min.js", 5_000), ("package-lock.json", 40_000), ("README.md", 9_000)]);
        Assert.Equal(["C#", "TypeScript"], shares.Select(s => s.Name));
        Assert.Equal([75d, 25d], shares.Select(s => s.Percent));
        Assert.All(shares, s => Assert.Matches("^#[0-9a-f]{6}$", s.Colour));

        // texts only: then they count; nothing known: nothing
        Assert.Equal("Markdown", Assert.Single(LanguageStats.Of([("README.md", 10)])).Name);
        Assert.Empty(LanguageStats.Of([("photo.png", 10), ("empty.cs", 0)]));
    }

    [Fact]
    public void Many_languages_end_in_one_rest()
    {
        var shares = LanguageStats.Of([("a.cs", 50), ("a.ts", 20), ("a.py", 10), ("a.go", 8), ("a.rs", 7), ("a.sql", 5)], max: 5, other: "Rest");
        Assert.Equal(["C#", "TypeScript", "Python", "Go", "Rest"], shares.Select(s => s.Name));
        Assert.Equal(12, shares[^1].Percent, 3);
        Assert.Equal(100, shares.Sum(s => s.Percent), 3);
    }

    [Fact]
    public void The_activity_is_grouped_by_day_person_and_repository()
    {
        ActivityRow Row(long id, string date, string action, string target, string? detail, string who, long? repo = 1)
            => new(id, DateTime.SpecifyKind(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc), action, target, detail, who, who.ToLowerInvariant(), repo, "/" + target);

        var days = Languages.In("en", () => FeedView.Days(
        [
            Row(6, "2026-12-20T10:00:00", "comment", "ada/engine#3", null, "Ada"),
            Row(5, "2026-12-20T09:59:00", "comment", "ada/engine#3", null, "Ada"),
            Row(4, "2026-12-20T09:00:00", "push", "ada/engine", "main|commits:2", "Ada"),
            Row(3, "2026-12-20T08:00:00", "issue.open", "ada/engine#3", "It breaks", "Bob"),
            Row(2, "2026-12-19T08:00:00", "push", "ada/engine", "main|commits:1", "Bob"),
            Row(1, "2026-12-19T07:00:00", "delete", "bob/old", null, "Bob", null),
        ], "UTC"));

        Assert.Equal([new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 19)], days.Select(d => d.Day));
        Assert.Equal(["Ada", "Bob"], days[0].Blocks.Select(b => b.Name));
        var ada = days[0].Blocks[0];
        Assert.Equal("ada/engine", ada.Place);
        Assert.Equal([2, 1], ada.Lines.Select(l => l.Times));
        Assert.Equal("Pushed 2 commits to main", ada.Lines[1].Text);
        Assert.Equal("Opened #3 It breaks", days[0].Blocks[1].Lines[0].Text);
        Assert.Equal(2, days[1].Blocks.Count);
        Assert.Null(days[1].Blocks[1].PlaceUrl);
    }

    [Fact]
    public void Every_action_of_the_log_has_a_short_text()
        => Assert.All(ActivityLog.Actions, a =>
        {
            var row = new ActivityRow(1, DateTime.UtcNow, a, "ada/engine#1", "x|commits:2", "Ada", "ada", 1, null);
            Assert.All(new[] { "en", "de" }, language => Assert.NotEqual(string.Empty, Languages.In(language, () => ActivityText.Short(row).Text)));
        });

    [Fact]
    public void An_avatar_has_a_fixed_hue_and_encodes_the_name()
    {
        Assert.Equal(Ui.Hue("Ada"), Ui.Hue("ada"));
        Assert.Matches("^mg-hue--[0-7]$", Ui.Hue(null));
        Assert.True(Enumerable.Range(0, 60).Select(i => Ui.Hue("person" + i)).Distinct().Count() > 5);
        Assert.DoesNotContain("<b", Ui.Avatar("<b>x", tip: "<i>\"").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"\"", Ui.Avatar("x", tip: "a\"b").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_keeps_one_h1_per_page_and_writes_no_inline_style()
    {
        var html = MarkdownRenderer.ToHtml("# Title\n\n## Part\n\n| a | b |\n|:--|--:|\n| 1 | 2 |\n\n`<td style=\"text-align: right;\">`");
        Assert.DoesNotContain("<h1", html, StringComparison.Ordinal);
        Assert.Contains("<h2 id=\"title\">Title</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<h3 id=\"part\">", html, StringComparison.Ordinal);
        Assert.Contains("<td align=\"right\">2</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td style", html, StringComparison.Ordinal);
        Assert.Contains("&lt;td style=", html, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task What_waits_for_a_person_is_assigned_to_review_or_failed()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var carol = await t.ActorAsync(await t.AddUserAsync("Carol"));
        var (created, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "notes", string.Empty, true, true, string.Empty, "main"));
        Assert.Null(await Collaborators.SetAsync(t.Context, ada, created!.Id, "bob", AccessLevel.Write));
        var repo = (await Repositories.GetAsync(t.Context, bob, created.Id))!;
        await FileEditor.SaveAsync(t.Context, bob, repo, new FileEdit("main", null, "idea.md", "# An idea\n", "Add an idea", "idea"), CancellationToken.None);
        repo = (await Repositories.GetAsync(t.Context, bob, created.Id))!;
        var (pull, errors) = await PullRequests.CreateAsync(t.Context, bob, repo, "main", "idea", new IssueInput("An idea", string.Empty, string.Empty, []), CancellationToken.None);
        Assert.Empty(errors);
        await Issues.CreateAsync(t.Context, bob, repo, new IssueInput("It breaks", string.Empty, "ada", []));

        var waits = await Issues.AttentionAsync(t.Context, ada, 10);
        Assert.Equal([("It breaks", "assigned"), ("An idea", "review")], waits.Select(w => (w.Issue.Title, w.Reason)));
        Assert.Equal("idea", waits[1].Issue.HeadBranch);
        Assert.Equal("Bob", waits[1].Issue.AuthorDisplay);

        // the author waits for nobody until a check fails; a stranger and a visitor see nothing of a private repository
        Assert.Empty(await Issues.AttentionAsync(t.Context, bob, 10));
        var head = (await PullRequests.GetAsync(t.Context, bob, repo, pull!.Value, CancellationToken.None))!.HeadCommit!;
        t.Db.CommitStatuses.Add(new CommitStatus { RepositoryId = repo.Id, CommitId = head, Context = "ci/build", State = CommitState.Failure });
        await t.Db.SaveChangesAsync();
        Assert.Equal(("An idea", "failed"), (await Issues.AttentionAsync(t.Context, bob, 10)).Select(w => (w.Issue.Title, w.Reason)).Single());
        Assert.Empty(await Issues.AttentionAsync(t.Context, carol, 10));
        Assert.Empty(await Issues.AttentionAsync(t.Context, Actor.Anonymous, 10));
    }

    [DbFact]
    public async Task A_glance_follows_the_pushes_and_leaves_an_empty_repository_out()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "empty", string.Empty, false, false, string.Empty, "main"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "engine", string.Empty, false, true, string.Empty, "main"));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        async Task<IReadOnlyDictionary<long, RepoGlance>> Load()
            => await RepoGlances.LoadAsync(t.Context, cache, (await Repositories.ListAsync(t.Context, ada, new RepoCriteria(null, null, null, "name", false, 1, 25))).Items);

        var before = await Load();
        Assert.Equal(repo!.Id, Assert.Single(before.Keys));
        Assert.Equal("Markdown", before[repo.Id].Language!.Name);

        var (_, _, errors) = await FileEditor.SaveAsync(t.Context, ada, repo, new FileEdit("main", null, "Engine.cs", "public class Engine;\n", "Start the engine", string.Empty), CancellationToken.None);
        Assert.Empty(errors);
        t.Db.ChangeTracker.Clear();
        var after = (await Load())[repo.Id];
        Assert.Equal("C#", after.Language!.Name);
        Assert.Equal("Start the engine", after.LastCommit!.Subject);
        Assert.Null(after.State);
    }
}
