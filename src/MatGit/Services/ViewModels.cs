using MatGit.Data;
using MatGit.Services.Git;

namespace MatGit.Services;

/// <summary>The choice of a branch or a tag (partial <c>Repo/_RefDialog</c>): the refs, the one shown, and the address of the same page at another ref.</summary>
public sealed record RefDialogModel(string Id, RefPath Current, IReadOnlyList<string> Branches, IReadOnlyList<string> Tags, string DefaultBranch, Func<string, string> Link);

/// <summary>A list of commits (partial <c>Repo/_CommitList</c>).</summary>
public sealed record CommitListModel(RepoView Repo, IReadOnlyList<GitCommit> Commits, string Zone, IReadOnlyDictionary<string, CommitState>? States = null);

/// <summary>A diff (partial <c>Repo/_Diff</c>): the repository, the diff, the commit the files are shown at (null: no links to the files).</summary>
public sealed record DiffModel(RepoView Repo, GitDiff Diff, string? At);

/// <summary>The timeline of an issue or a pull request (partial <c>Repo/_Timeline</c>).</summary>
public sealed record TimelineModel(RepoView Repo, IssueView Issue, IReadOnlyList<CommentView> Timeline, string Zone);

/// <summary>A list of issues or pull requests with its tools (partial <c>Repo/_IssueTable</c>): the repository is shown when the list spans several.</summary>
public sealed record IssueTableModel(IssueList List, bool ShowRepository, string Zone);

/// <summary>The members of an organization or the collaborators of a repository (partial <c>_MemberTable</c>): remove in the row when allowed.</summary>
public sealed record MemberTableModel(IReadOnlyList<MemberRow> Items, string Caption, string? RemoveAction, bool CanRemove, string EmptyText, string? Note = null);
