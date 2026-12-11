using System.Text.Json.Serialization;

namespace MatGit.Services.Api;

// The shapes of the Gitea API (api/v1, Gitea 1.22), written in snake_case (ApiShapes.Json): the REST API answers with them and the webhooks send them, so tools
// written for Gitea (tea, the SDKs, CI systems) and receivers written for GitHub (the payloads of Gitea follow GitHub) understand MatGit. Fields MatGit has no
// feature for keep their neutral value (no milestone, no wiki, no review), so a client finds every field it reads.

/// <summary>A person or an organization (<c>id</c> is the id of the owner: people and organizations share the namespace, as in Gitea).</summary>
public sealed record ApiUser
{
    public long Id { get; init; }

    public string Login { get; init; } = string.Empty;

    public string LoginName { get; init; } = string.Empty;

    public long SourceId { get; init; }

    public string FullName { get; init; } = string.Empty;

    /// <summary>The address: only for the person themselves and administrators; else one that never receives mail.</summary>
    public string Email { get; init; } = string.Empty;

    public string AvatarUrl { get; init; } = string.Empty;

    public string HtmlUrl { get; init; } = string.Empty;

    public string Language { get; init; } = string.Empty;

    public bool IsAdmin { get; init; }

    public DateTimeOffset? LastLogin { get; init; }

    public DateTimeOffset? Created { get; init; }

    public bool Restricted { get; init; }

    public bool Active { get; init; } = true;

    public bool ProhibitLogin { get; init; }

    public string Location { get; init; } = string.Empty;

    public string Website { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    /// <summary><c>public</c> or <c>private</c> (an organization only its members see).</summary>
    public string Visibility { get; init; } = "public";

    public int FollowersCount { get; init; }

    public int FollowingCount { get; init; }

    public int StarredReposCount { get; init; }

    public string Username { get; init; } = string.Empty;
}

public sealed record ApiPermission(bool Admin, bool Push, bool Pull);

public sealed record ApiRepository
{
    public long Id { get; init; }

    public ApiUser Owner { get; init; } = new();

    public string Name { get; init; } = string.Empty;

    public string FullName { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public bool Empty { get; init; }

    public bool Private { get; init; }

    public bool Fork { get; init; }

    public bool Template { get; init; }

    public ApiRepository? Parent { get; init; }

    public bool Mirror { get; init; }

    /// <summary>The size on disk in KiB.</summary>
    public long Size { get; init; }

    public string Language { get; init; } = string.Empty;

    public string HtmlUrl { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public string Link { get; init; } = string.Empty;

    public string SshUrl { get; init; } = string.Empty;

    public string CloneUrl { get; init; } = string.Empty;

    public string OriginalUrl { get; init; } = string.Empty;

    public string Website { get; init; } = string.Empty;

    public int StarsCount { get; init; }

    public int ForksCount { get; init; }

    public int WatchersCount { get; init; }

    public int OpenIssuesCount { get; init; }

    public int OpenPrCounter { get; init; }

    public int ReleaseCounter { get; init; }

    public string DefaultBranch { get; init; } = string.Empty;

    public bool Archived { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public ApiPermission Permissions { get; init; } = new(false, false, false);

    public bool HasIssues { get; init; }

    public bool HasWiki { get; init; }

    public bool HasPullRequests { get; init; }

    public bool HasProjects { get; init; }

    public bool HasReleases { get; init; }

    public bool HasPackages { get; init; }

    public bool HasActions { get; init; }

    public bool IgnoreWhitespaceConflicts { get; init; }

    public bool AllowMergeCommits { get; init; } = true;

    public bool AllowRebase { get; init; }

    public bool AllowRebaseExplicit { get; init; }

    public bool AllowSquashMerge { get; init; } = true;

    public bool AllowFastForwardOnlyMerge { get; init; } = true;

    public bool AllowRebaseUpdate { get; init; }

    public bool DefaultDeleteBranchAfterMerge { get; init; }

    public string DefaultMergeStyle { get; init; } = "merge";

    public bool DefaultAllowMaintainerEdit { get; init; }

    public string AvatarUrl { get; init; } = string.Empty;

    public bool Internal { get; init; }

    public string MirrorInterval { get; init; } = string.Empty;

    public string ObjectFormatName { get; init; } = "sha1";

    public IReadOnlyList<string> Topics { get; init; } = [];
}

/// <summary>The repository of an issue, in short.</summary>
public sealed record ApiRepositoryMeta(long Id, string Name, string Owner, string FullName);

public sealed record ApiLabel
{
    public long Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public bool Exclusive { get; init; }

    public bool IsArchived { get; init; }

    /// <summary>Six hex digits without <c>#</c>, as Gitea writes them.</summary>
    public string Color { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;
}

/// <summary>What an issue says about the pull request it is.</summary>
public sealed record ApiPullRequestMeta(bool Merged, DateTimeOffset? MergedAt, bool Draft, string HtmlUrl);

public sealed record ApiIssue
{
    public long Id { get; init; }

    public string Url { get; init; } = string.Empty;

    public string HtmlUrl { get; init; } = string.Empty;

    public int Number { get; init; }

    public ApiUser User { get; init; } = new();

    public string OriginalAuthor { get; init; } = string.Empty;

    public long OriginalAuthorId { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public string Ref { get; init; } = string.Empty;

    public IReadOnlyList<object> Assets { get; init; } = [];

    public IReadOnlyList<ApiLabel> Labels { get; init; } = [];

    public object? Milestone { get; init; }

    public ApiUser? Assignee { get; init; }

    public IReadOnlyList<ApiUser>? Assignees { get; init; }

    /// <summary><c>open</c> or <c>closed</c>.</summary>
    public string State { get; init; } = "open";

    public bool IsLocked { get; init; }

    public int Comments { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public DateTimeOffset? ClosedAt { get; init; }

    public DateTimeOffset? DueDate { get; init; }

    public ApiPullRequestMeta? PullRequest { get; init; }

    public ApiRepositoryMeta Repository { get; init; } = new(0, string.Empty, string.Empty, string.Empty);

    public int PinOrder { get; init; }
}

public sealed record ApiComment
{
    public long Id { get; init; }

    public string HtmlUrl { get; init; } = string.Empty;

    public string PullRequestUrl { get; init; } = string.Empty;

    public string IssueUrl { get; init; } = string.Empty;

    public ApiUser User { get; init; } = new();

    public string OriginalAuthor { get; init; } = string.Empty;

    public long OriginalAuthorId { get; init; }

    public string Body { get; init; } = string.Empty;

    public IReadOnlyList<object> Assets { get; init; } = [];

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A branch of a pull request: its name (<c>owner:branch</c> for a fork in <c>label</c>), its commit and its repository.</summary>
public sealed record ApiPullBranch(string Label, string Ref, string Sha, long RepoId, ApiRepository? Repo);

public sealed record ApiPullRequest
{
    public long Id { get; init; }

    public string Url { get; init; } = string.Empty;

    public int Number { get; init; }

    public ApiUser User { get; init; } = new();

    public string Title { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public IReadOnlyList<ApiLabel> Labels { get; init; } = [];

    public object? Milestone { get; init; }

    public ApiUser? Assignee { get; init; }

    public IReadOnlyList<ApiUser>? Assignees { get; init; }

    public IReadOnlyList<ApiUser> RequestedReviewers { get; init; } = [];

    public string State { get; init; } = "open";

    public bool Draft { get; init; }

    public bool IsLocked { get; init; }

    public int Comments { get; init; }

    public string HtmlUrl { get; init; } = string.Empty;

    public string DiffUrl { get; init; } = string.Empty;

    public string PatchUrl { get; init; } = string.Empty;

    public bool Mergeable { get; init; }

    public bool Merged { get; init; }

    public DateTimeOffset? MergedAt { get; init; }

    public string? MergeCommitSha { get; init; }

    public ApiUser? MergedBy { get; init; }

    public bool AllowMaintainerEdit { get; init; }

    public ApiPullBranch Base { get; init; } = new(string.Empty, string.Empty, string.Empty, 0, null);

    public ApiPullBranch Head { get; init; } = new(string.Empty, string.Empty, string.Empty, 0, null);

    public string MergeBase { get; init; } = string.Empty;

    public DateTimeOffset? DueDate { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public DateTimeOffset? ClosedAt { get; init; }

    public int PinOrder { get; init; }
}

/// <summary>A person of a commit; <c>username</c> is the account whose address it is (empty when there is none).</summary>
public sealed record ApiCommitUser(string Name, string Email, string Username);

/// <summary>A commit as a push payload and a branch show it.</summary>
public sealed record ApiPayloadCommit
{
    public string Id { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public ApiCommitUser Author { get; init; } = new(string.Empty, string.Empty, string.Empty);

    public ApiCommitUser Committer { get; init; } = new(string.Empty, string.Empty, string.Empty);

    public object? Verification { get; init; }

    public DateTimeOffset Timestamp { get; init; }

    public IReadOnlyList<string>? Added { get; init; }

    public IReadOnlyList<string>? Removed { get; init; }

    public IReadOnlyList<string>? Modified { get; init; }
}

public sealed record ApiBranch
{
    public string Name { get; init; } = string.Empty;

    public ApiPayloadCommit Commit { get; init; } = new();

    public bool Protected { get; init; }

    public int RequiredApprovals { get; init; }

    public bool EnableStatusCheck { get; init; }

    public IReadOnlyList<string> StatusCheckContexts { get; init; } = [];

    public bool UserCanPush { get; init; }

    public bool UserCanMerge { get; init; }

    public string EffectiveBranchProtectionName { get; init; } = string.Empty;
}

/// <summary>What an edit changed: the old title or text (only what changed is written).</summary>
public sealed record ApiChanges
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiChangeFrom? Title { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiChangeFrom? Body { get; init; }
}

public sealed record ApiChangeFrom(string From);

/// <summary>The payload of <c>push</c>: one ref, with the commits it got (oldest first, at most 50; <c>total_commits</c> counts all).</summary>
public sealed record ApiPushPayload
{
    public string Ref { get; init; } = string.Empty;

    public string Before { get; init; } = string.Empty;

    public string After { get; init; } = string.Empty;

    public string CompareUrl { get; init; } = string.Empty;

    public IReadOnlyList<ApiPayloadCommit> Commits { get; init; } = [];

    public int TotalCommits { get; init; }

    public ApiPayloadCommit? HeadCommit { get; init; }

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Pusher { get; init; } = new();

    public ApiUser Sender { get; init; } = new();

    public bool Created { get; init; }

    public bool Deleted { get; init; }

    public bool Forced { get; init; }
}

/// <summary>The payload of <c>issues</c>.</summary>
public sealed record ApiIssuePayload
{
    public string Action { get; init; } = string.Empty;

    public int Number { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiChanges? Changes { get; init; }

    public ApiIssue Issue { get; init; } = new();

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Sender { get; init; } = new();

    public string CommitId { get; init; } = string.Empty;
}

/// <summary>The payload of <c>pull_request</c> (a merge is <c>closed</c> with <c>merged</c>, as in Gitea and GitHub; a push to its head is <c>synchronized</c>).</summary>
public sealed record ApiPullRequestPayload
{
    public string Action { get; init; } = string.Empty;

    public int Number { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiChanges? Changes { get; init; }

    public ApiPullRequest PullRequest { get; init; } = new();

    public ApiUser? RequestedReviewer { get; init; }

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Sender { get; init; } = new();

    public string CommitId { get; init; } = string.Empty;

    public object? Review { get; init; }
}

/// <summary>The payload of <c>issue_comment</c> (also for the comments of a pull request: <c>is_pull</c>, with <c>pull_request</c>).</summary>
public sealed record ApiIssueCommentPayload
{
    public string Action { get; init; } = string.Empty;

    public ApiIssue Issue { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiPullRequest? PullRequest { get; init; }

    public ApiComment Comment { get; init; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiChanges? Changes { get; init; }

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Sender { get; init; } = new();

    public bool IsPull { get; init; }
}

/// <summary>The webhook itself, as the <c>ping</c> shows it.</summary>
public sealed record ApiHookInfo(long Id, string Type, bool Active, IReadOnlyList<string> Events, ApiHookConfig Config);

public sealed record ApiHookConfig(string Url, string ContentType);

/// <summary>The payload of <c>ping</c> (the test of an empty repository).</summary>
public sealed record ApiPingPayload
{
    public string Zen { get; init; } = string.Empty;

    public long HookId { get; init; }

    public ApiHookInfo? Hook { get; init; }

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Sender { get; init; } = new();
}

/// <summary>An error as Gitea answers it.</summary>
public sealed record ApiError(string Message, string Url = "");

/// <summary>The answer of <c>/repos/search</c>.</summary>
public sealed record ApiSearchResult(bool Ok, IReadOnlyList<ApiRepository> Data);

/// <summary>The version the API follows (<c>/version</c>).</summary>
public sealed record ApiVersion(string Version);

// what the API takes (snake_case too)

public sealed record ApiCreateRepoOption(string? Name, string? Description, bool? Private, bool? AutoInit, string? Gitignores, string? DefaultBranch);

/// <summary>A report of a check of a commit (Gitea's <c>CommitStatus</c>).</summary>
public sealed record ApiCommitStatus
{
    public long Id { get; init; }

    /// <summary><c>pending</c>, <c>success</c>, <c>error</c>, <c>failure</c> or <c>warning</c>.</summary>
    public string State { get; init; } = string.Empty;

    public string TargetUrl { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public string Context { get; init; } = string.Empty;

    public ApiUser Creator { get; init; } = new();

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>The checks of a commit together (Gitea's <c>CombinedStatus</c>): the newest report of each and the worst state of them.</summary>
public sealed record ApiCombinedStatus
{
    public string State { get; init; } = string.Empty;

    public string Sha { get; init; } = string.Empty;

    public int TotalCount { get; init; }

    public IReadOnlyList<ApiCommitStatus> Statuses { get; init; } = [];

    public ApiRepository Repository { get; init; } = new();

    public string CommitUrl { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;
}

/// <summary>The payload of <c>status</c> (Gitea's <c>CommitStatusPayload</c>, close to GitHub's): one report of a check and the commit it is about.</summary>
public sealed record ApiStatusPayload
{
    public long Id { get; init; }

    public string Sha { get; init; } = string.Empty;

    public string State { get; init; } = string.Empty;

    public string Context { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string TargetUrl { get; init; } = string.Empty;

    public ApiPayloadCommit? Commit { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public ApiRepository Repository { get; init; } = new();

    public ApiUser Sender { get; init; } = new();
}

/// <summary>The body of a new report of a check (<c>POST …/statuses/{sha}</c>).</summary>
public sealed record ApiCreateStatusOption(string? State, string? TargetUrl, string? Description, string? Context);

public sealed record ApiCreateIssueOption(string? Title, string? Body, string? Assignee, IReadOnlyList<string>? Assignees, IReadOnlyList<long>? Labels, bool? Closed);

public sealed record ApiEditIssueOption(string? Title, string? Body, string? State);

public sealed record ApiCreateCommentOption(string? Body);
