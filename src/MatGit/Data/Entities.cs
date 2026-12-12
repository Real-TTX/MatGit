namespace MatGit.Data;

/// <summary>What every record has: an Id (BIGINT) and who created and changed it, and when (the columns are filled by <see cref="AppDbContext"/>).</summary>
public abstract class Entity
{
    public long Id { get; set; }

    public DateTime CreateDate { get; set; }

    public long? CreateUserId { get; set; }

    public DateTime UpdateDate { get; set; }

    public long? UpdateUserId { get; set; }
}

/// <summary>A record that supports soft delete: 0 = deleted, 1 = created, 2 = updated. A deleted record is hidden by a query filter.</summary>
public abstract class SoftEntity : Entity
{
    public const short Deleted = 0;
    public const short Created = 1;
    public const short Updated = 2;

    public short UpdateState { get; set; } = Created;
}

public enum UserRole
{
    Admin = 1,
    User = 2,
}

/// <summary>A person's account. Its name in the addresses (<c>/matthias/project</c>) is the <see cref="Owner"/> it has: people and organizations share one namespace.</summary>
public sealed class User : SoftEntity
{
    /// <summary>The address to sign in with; unique, stored in lower case.</summary>
    public string Email { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.User;

    public bool IsActive { get; set; } = true;

    /// <summary>The IANA time zone dates are shown in.</summary>
    public string TimeZone { get; set; } = "Europe/Berlin";

    /// <summary>The language of the interface: en or de; empty = the language of the browser.</summary>
    public string Language { get; set; } = string.Empty;

    public int FailedLogins { get; set; }

    public DateTime? LockoutUntil { get; set; }

    public DateTime? LastLoginDate { get; set; }

    /// <summary>system, light or dark.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>standard, paper, contrast or oled.</summary>
    public string Scheme { get; set; } = "standard";

    /// <summary>The person of MatIdentity (the claim <c>sub</c>) this account is linked with; null = a local account only.</summary>
    public string? ExternalSubject { get; set; }

    /// <summary>Mails about the issues and pull requests the person takes part in (only when MatSMTP is connected).</summary>
    public bool EmailNotifications { get; set; } = true;

    /// <summary>The name of the person in the addresses (its own row in <c>Owner</c>).</summary>
    public long OwnerId { get; set; }

    public Owner? Owner { get; set; }
}

/// <summary>A signed-in browser. The cookie carries the <see cref="Token"/>; the session lives in the database.</summary>
public sealed class UserSession : Entity
{
    public Guid Token { get; set; } = Guid.NewGuid();

    public long UserId { get; set; }

    public User? User { get; set; }

    public DateTime LastSeenDate { get; set; }

    public DateTime ExpiresDate { get; set; }

    public bool IsRevoked { get; set; }

    public string? UserAgent { get; set; }

    public string? IpAddress { get; set; }

    /// <summary>The ID token of a sign-in through MatIdentity (for the sign-out there); null for a local sign-in. A secret: never exported.</summary>
    public string? IdentityToken { get; set; }

    /// <summary>The session of MatIdentity (the claim <c>sid</c>) this session started with: the back-channel logout ends it by this.</summary>
    public string? IdentitySessionId { get; set; }
}

/// <summary>A person or an organization: the first part of the address of every repository it has.</summary>
public enum OwnerKind
{
    User = 1,
    Organization = 2,
}

/// <summary>Who sees an organization and its members.</summary>
public enum OwnerVisibility
{
    /// <summary>Everybody (also without an account, unless the installation asks everybody to sign in).</summary>
    Public = 0,

    /// <summary>Only its members (and administrators).</summary>
    Private = 1,
}

/// <summary>
/// A name in the addresses: a person (<see cref="OwnerKind.User"/>, the row of its <see cref="User"/>) or an organization. People and organizations share the namespace,
/// so <see cref="LowerName"/> is unique among the owners that exist; a deleted owner frees its name.
/// </summary>
public sealed class Owner : SoftEntity
{
    /// <summary>The name as it was written (<c>Matthias</c>); letters, digits, <c>- _ .</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The name in lower case, what addresses are compared with.</summary>
    public string LowerName { get; set; } = string.Empty;

    public OwnerKind Kind { get; set; } = OwnerKind.User;

    /// <summary>The full name of an organization; for a person it follows the display name of the account.</summary>
    public string? FullName { get; set; }

    public string? Description { get; set; }

    public string? Website { get; set; }

    public string? Location { get; set; }

    public OwnerVisibility Visibility { get; set; } = OwnerVisibility.Public;
}

/// <summary>What a person may do in a repository. The levels include each other.</summary>
public enum AccessLevel
{
    None = 0,

    /// <summary>See the code, clone it, open issues and comment.</summary>
    Read = 1,

    /// <summary>Also push, manage issues, pull requests and labels, merge.</summary>
    Write = 2,

    /// <summary>Also the settings of the repository, its collaborators and deleting it.</summary>
    Admin = 3,
}

/// <summary>A member of an organization: its <see cref="Access"/> holds in every repository of the organization; <see cref="AccessLevel.Admin"/> also manages the organization.</summary>
public sealed class OrganizationMember : Entity
{
    public long OrganizationId { get; set; }

    public Owner? Organization { get; set; }

    public long UserId { get; set; }

    public User? User { get; set; }

    public AccessLevel Access { get; set; } = AccessLevel.Read;
}

/// <summary>
/// A repository. Its files are a bare Git repository in the volume, named after its <see cref="Entity.Id"/> (<c>/data/repositories/42.git</c>), so a new name or a new owner
/// moves nothing on disk. A deleted repository frees its name; its files are removed when it is deleted.
/// </summary>
public sealed class Repository : SoftEntity
{
    public long OwnerId { get; set; }

    public Owner? Owner { get; set; }

    /// <summary>The name as it was written (<c>MatGit</c>); letters, digits, <c>- _ .</c>, never ending in <c>.git</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public string LowerName { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? Website { get; set; }

    /// <summary>Only people with access see a private repository; a public one is read by everybody.</summary>
    public bool IsPrivate { get; set; }

    /// <summary>An archived repository is read only: nobody pushes, opens or changes issues.</summary>
    public bool IsArchived { get; set; }

    /// <summary>The branch that is shown first and that pull requests go into by default.</summary>
    public string DefaultBranch { get; set; } = "main";

    /// <summary>Nothing pushed yet (no branch).</summary>
    public bool IsEmpty { get; set; } = true;

    public bool HasIssues { get; set; } = true;

    public bool HasPullRequests { get; set; } = true;

    /// <summary>The repository this one is a fork of (null for an original).</summary>
    public long? ForkOfId { get; set; }

    public Repository? ForkOf { get; set; }

    /// <summary>The size of the files on disk, measured after every push.</summary>
    public long Size { get; set; }

    public int StarCount { get; set; }

    public int ForkCount { get; set; }

    public int OpenIssueCount { get; set; }

    public int OpenPullCount { get; set; }

    /// <summary>The number the next issue or pull request gets (both share the numbers, #1, #2 …).</summary>
    public int NextNumber { get; set; } = 1;

    public DateTime? LastPushDate { get; set; }
}

/// <summary>A person given access to one repository.</summary>
public sealed class Collaborator : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    public long UserId { get; set; }

    public User? User { get; set; }

    public AccessLevel Access { get; set; } = AccessLevel.Write;
}

/// <summary>A star of a person on a repository.</summary>
public sealed class Star : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    public long UserId { get; set; }
}

/// <summary>
/// An issue or a pull request (<see cref="IsPull"/>; the pull request has its <see cref="PullRequest"/> beside it). The two share the numbers of a repository.
/// </summary>
public sealed class Issue : SoftEntity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    public int Number { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    /// <summary>Who wrote it; null once the account was erased (the text stays, written by "a deleted account").</summary>
    public long? AuthorId { get; set; }

    public User? Author { get; set; }

    public bool IsPull { get; set; }

    public bool IsClosed { get; set; }

    public DateTime? ClosedDate { get; set; }

    public long? AssigneeId { get; set; }

    public User? Assignee { get; set; }

    public int CommentCount { get; set; }

    public PullRequest? Pull { get; set; }

    public List<IssueLabel> Labels { get; set; } = [];
}

/// <summary>How a pull request was merged.</summary>
public enum MergeStyle
{
    /// <summary>A merge commit with both parents.</summary>
    Merge = 1,

    /// <summary>All changes as one new commit on the base branch.</summary>
    Squash = 2,

    /// <summary>The base branch is moved to the head (only when nothing happened on the base meanwhile).</summary>
    FastForward = 3,
}

/// <summary>
/// The branches of a pull request: <see cref="HeadBranch"/> of <see cref="HeadRepositoryId"/> (the same repository or a fork of it) into <see cref="BaseBranch"/> of the
/// repository of the issue. The head is fetched into the base repository as <c>refs/pull/&lt;number&gt;/head</c>, so the base can show and merge it.
/// </summary>
public sealed class PullRequest : Entity
{
    public long IssueId { get; set; }

    public Issue? Issue { get; set; }

    public long HeadRepositoryId { get; set; }

    public Repository? HeadRepository { get; set; }

    public string HeadBranch { get; set; } = string.Empty;

    public string BaseBranch { get; set; } = string.Empty;

    /// <summary>The commit the head was at, the last time it was fetched.</summary>
    public string? HeadCommit { get; set; }

    public bool IsMerged { get; set; }

    public DateTime? MergedDate { get; set; }

    public long? MergedById { get; set; }

    public string? MergeCommit { get; set; }

    /// <summary>The commit of the base when it was merged: the diff of a merged pull request stays what it was.</summary>
    public string? MergeBase { get; set; }

    public MergeStyle? Style { get; set; }
}

/// <summary>What an entry of the timeline of an issue is.</summary>
public enum CommentKind
{
    Comment = 0,
    Closed = 1,
    Reopened = 2,
    Merged = 3,
    Renamed = 4,
    Assigned = 5,
    Unassigned = 6,
    Labeled = 7,
    Pushed = 8,
}

/// <summary>A comment of an issue or a pull request, or an event of its timeline (closed, reopened, renamed …) with <see cref="Detail"/>.</summary>
public sealed class IssueComment : SoftEntity
{
    public long IssueId { get; set; }

    public Issue? Issue { get; set; }

    /// <summary>Who wrote it; null once the account was erased (the text stays, written by "a deleted account").</summary>
    public long? AuthorId { get; set; }

    public User? Author { get; set; }

    public CommentKind Kind { get; set; } = CommentKind.Comment;

    public string Body { get; set; } = string.Empty;

    /// <summary>What an event is about (the old title, the label, the commit).</summary>
    public string? Detail { get; set; }
}

/// <summary>A label of a repository; its colour is data (a dot next to the name).</summary>
public sealed class Label : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary><c>#rrggbb</c>.</summary>
    public string Colour { get; set; } = "#6b7280";

    public string? Description { get; set; }
}

public sealed class IssueLabel : Entity
{
    public long IssueId { get; set; }

    public Issue? Issue { get; set; }

    public long LabelId { get; set; }

    public Label? Label { get; set; }
}

/// <summary>What a personal access token may do.</summary>
public enum TokenScope
{
    /// <summary>Clone and pull the repositories the person may read.</summary>
    Read = 1,

    /// <summary>Also push where the person may write.</summary>
    Write = 2,
}

/// <summary>A personal access token: the password for Git over HTTPS. Only its SHA-256 is kept; the secret is shown once.</summary>
public sealed class AccessToken : Entity
{
    public Guid Token { get; set; } = Guid.NewGuid();

    public long UserId { get; set; }

    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    public TokenScope Scope { get; set; } = TokenScope.Write;

    public string SecretHash { get; set; } = string.Empty;

    /// <summary>The first characters of the secret, so the person recognises it.</summary>
    public string SecretPrefix { get; set; } = string.Empty;

    public DateTime? ExpiresDate { get; set; }

    public DateTime? LastUsedDate { get; set; }
}

/// <summary>What a webhook is sent for; a webhook takes several (the names of the events are those of Gitea and GitHub).</summary>
[Flags]
public enum WebhookEvents
{
    None = 0,

    /// <summary><c>push</c>: branches and tags pushed, created or deleted (also by a merge or a commit in the browser).</summary>
    Push = 1,

    /// <summary><c>issues</c>: an issue opened, edited, closed or reopened, its assignee or labels changed.</summary>
    Issues = 2,

    /// <summary><c>pull_request</c>: a pull request opened, edited, closed, reopened, merged, or its head pushed.</summary>
    PullRequest = 4,

    /// <summary><c>issue_comment</c>: a comment of an issue or a pull request written, changed or deleted.</summary>
    IssueComment = 8,

    /// <summary><c>status</c>: a CI system or a tool reported the state of a commit (<see cref="CommitStatus"/>).</summary>
    Status = 16,
}

/// <summary>The state of a check of a commit, with the names of Gitea and GitHub. The order is from bad to good: the worst state of several is the one they add up to.</summary>
public enum CommitState
{
    /// <summary>The check itself broke (not the code).</summary>
    Error = 0,

    /// <summary>The check ran and the code failed it.</summary>
    Failure = 1,

    /// <summary>Passed with a warning (Gitea's state; it does not satisfy a required check).</summary>
    Warning = 2,

    /// <summary>Waiting or running.</summary>
    Pending = 3,

    Success = 4,
}

/// <summary>
/// A state a CI system or a tool reported for a commit (<c>POST /api/v1/repos/{owner}/{repo}/statuses/{sha}</c>, as in Gitea and GitHub). Every report is a row of its
/// own; the newest one of a <see cref="Context"/> is the state of that check, the worst of those is the state of the commit (<see cref="Services.CommitStatuses"/>).
/// </summary>
public sealed class CommitStatus : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    /// <summary>The full id of the commit (40 or 64 hex digits, lower case).</summary>
    public string CommitId { get; set; } = string.Empty;

    /// <summary>The name of the check (<c>ci/build</c>, <c>tests</c>); <c>default</c> when the reporter gave none.</summary>
    public string Context { get; set; } = "default";

    public CommitState State { get; set; } = CommitState.Pending;

    /// <summary>Where the check can be seen (the run of the CI); http or https only.</summary>
    public string? TargetUrl { get; set; }

    public string? Description { get; set; }

    /// <summary>Who reported it (the person of the token); null once the account was erased, and for a report of a check source.</summary>
    public long? CreatorId { get; set; }

    public User? Creator { get; set; }

    /// <summary>The check source that reported it (<see cref="CheckSource"/>, its token <c>mgc_…</c>); null for a report of a person, and once the source was deleted.</summary>
    public long? SourceId { get; set; }

    public CheckSource? Source { get; set; }
}

/// <summary>
/// A check source of a repository: a CI runner or an app that reports checks with a token of its own (<c>mgc_…</c>, kept as a hash only). The names of the checks it
/// owns (<see cref="Contexts"/>, patterns with <c>*</c>) are bound to it: nobody else reports them, and a branch rule counts only its reports of them.
/// </summary>
public sealed class CheckSource : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The names of the checks the source owns, one per line; <c>*</c> stands for any text (<c>ci/*</c>).</summary>
    public string Contexts { get; set; } = string.Empty;

    public string SecretHash { get; set; } = string.Empty;

    /// <summary>The first characters of the secret, so the administrators recognise it.</summary>
    public string SecretPrefix { get; set; } = string.Empty;

    public DateTime? LastUsedDate { get; set; }
}

/// <summary>
/// A rule for the branches of a repository whose name matches <see cref="Pattern"/> (<c>main</c>, <c>release/*</c>): what a push may not do and what a pull request into
/// them needs. Several rules that match a branch add up. git over HTTP and SSH enforce it with a <c>pre-receive</c> hook (<see cref="Services.Git.GitHooks"/>), the
/// browser and the merge of a pull request in the business layer (<see cref="Services.BranchRules"/>).
/// </summary>
public sealed class BranchRule : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    /// <summary>The name of a branch, or a pattern where <c>*</c> stands for any text (also <c>/</c>).</summary>
    public string Pattern { get; set; } = string.Empty;

    /// <summary>No push that rewrites the branch (its old commit is not part of the new one).</summary>
    public bool BlockForcePush { get; set; } = true;

    /// <summary>Nobody deletes the branch (by a push, in the browser, after a merge).</summary>
    public bool BlockDeletion { get; set; } = true;

    /// <summary>
    /// Once the branch is there, it changes only by merging a pull request in MatGit: no push, no commit in the browser. Making it is allowed (the first push of a
    /// repository, a new release branch), as on GitHub.
    /// </summary>
    public bool RequirePullRequest { get; set; }

    /// <summary>The checks (<see cref="CommitStatus.Context"/>) that must be <see cref="CommitState.Success"/> at the head of a pull request before it is merged; one per line.</summary>
    public string? RequiredChecks { get; set; }
}

/// <summary>Where a delivery of a webhook is.</summary>
public enum DeliveryState
{
    /// <summary>Waiting in the queue.</summary>
    Pending = 0,

    /// <summary>Being sent right now.</summary>
    Sending = 1,

    /// <summary>The receiver answered with 2xx.</summary>
    Succeeded = 2,

    /// <summary>Another answer, no answer in time, or not allowed (an address of the local network).</summary>
    Failed = 3,
}

/// <summary>
/// A webhook of a repository: MatGit posts a JSON payload (the shapes of Gitea, close to GitHub) to <see cref="Url"/> for the events it takes, signed with HMAC-SHA256
/// when it has a secret. The secret is kept protected with ASP.NET Core DataProtection (<see cref="SecretProtected"/>) and never shown again.
/// </summary>
public sealed class Webhook : Entity
{
    public long RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    /// <summary>The http or https address the payload is posted to.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The secret of the signature, protected with DataProtection (only MatGit reads it back); null = the deliveries are not signed.</summary>
    public string? SecretProtected { get; set; }

    public WebhookEvents Events { get; set; } = WebhookEvents.Push;

    /// <summary>An inactive webhook keeps its settings and sends nothing (but a test).</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>When the last delivery was sent, how it went and the HTTP status of its answer (the list of the webhooks shows them).</summary>
    public DateTime? LastDeliveryDate { get; set; }

    public DeliveryState? LastState { get; set; }

    public int? LastStatusCode { get; set; }
}

/// <summary>
/// One delivery of a webhook: the request as it was sent (event, address, headers, payload) and the answer (status, headers, the start of the body, the time it took).
/// It is written before it is sent (so a restart loses nothing) and kept 30 days.
/// </summary>
public sealed class WebhookDelivery : Entity
{
    public long WebhookId { get; set; }

    public Webhook? Webhook { get; set; }

    /// <summary>The id of the delivery the receiver sees (<c>X-MatGit-Delivery</c>, <c>X-GitHub-Delivery</c>, <c>X-Gitea-Delivery</c>).</summary>
    public Guid DeliveryId { get; set; } = Guid.NewGuid();

    /// <summary><c>push</c>, <c>issues</c>, <c>pull_request</c>, <c>issue_comment</c> or <c>ping</c>.</summary>
    public string Event { get; set; } = string.Empty;

    /// <summary>What happened (<c>opened</c>, <c>closed</c>, <c>created</c> …); null for a push.</summary>
    public string? Action { get; set; }

    /// <summary>A test from the page of the webhook (sent also when it is inactive).</summary>
    public bool IsTest { get; set; }

    /// <summary>The address it was sent to.</summary>
    public string Url { get; set; } = string.Empty;

    public string RequestBody { get; set; } = string.Empty;

    /// <summary>The headers as they were sent, one per line (<c>Name: value</c>).</summary>
    public string? RequestHeaders { get; set; }

    public DeliveryState State { get; set; } = DeliveryState.Pending;

    public int? StatusCode { get; set; }

    public string? ResponseHeaders { get; set; }

    /// <summary>The start of the answer (at most 16 KB).</summary>
    public string? ResponseBody { get; set; }

    /// <summary>Why it failed without an answer: <c>timeout</c>, <c>local-network</c>, <c>interrupted</c> or the message of the connection.</summary>
    public string? Error { get; set; }

    public int? DurationMs { get; set; }

    public DateTime? DeliveredDate { get; set; }
}

/// <summary>
/// A public SSH key of a person: git over SSH signs in with it (<c>Services/SshKeys</c>). The key is kept as OpenSSH writes it (its type and the base64 of its
/// blob); its <see cref="Fingerprint"/> (SHA-256, as <c>ssh-keygen -l</c> shows it) is unique, so a key belongs to one person.
/// </summary>
public sealed class SshKey : Entity
{
    public long UserId { get; set; }

    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary><c>ssh-ed25519</c>, <c>ecdsa-sha2-nistp256</c>, <c>ssh-rsa</c>, <c>sk-ssh-ed25519@openssh.com</c> …</summary>
    public string KeyType { get; set; } = string.Empty;

    /// <summary>The key itself: the base64 of its blob (the second part of a line of <c>authorized_keys</c>).</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary><c>SHA256:</c> and the base64 of the hash of the blob, without padding.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>What git with this key may: read and write (as the person may), or only read.</summary>
    public TokenScope Scope { get; set; } = TokenScope.Write;

    public DateTime? LastUsedDate { get; set; }
}

/// <summary>What happened (pushed, created, opened, merged …): the feed of the overview and the log of the administration. Never a secret.</summary>
public sealed class Activity : Entity
{
    public long? UserId { get; set; }

    /// <summary>An app of the platform that acted (none yet), or a name for work in the background.</summary>
    public string? Consumer { get; set; }

    public string Action { get; set; } = string.Empty;

    public long? RepositoryId { get; set; }

    /// <summary>The thing it is about: a repository, a branch, an issue (<c>#12</c>), a person.</summary>
    public string? Target { get; set; }

    public string? Detail { get; set; }

    /// <summary>The address it leads to (in this app).</summary>
    public string? Url { get; set; }

    public DateTime OccurredDate { get; set; }
}

/// <summary>The settings of the installation (one row, Id 1).</summary>
public sealed class SystemSetting : Entity
{
    /// <summary>Anybody may create an account (else only administrators do).</summary>
    public bool RegistrationOpen { get; set; } = true;

    /// <summary>The public address (clone addresses, links in mails); empty = the address of the request.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>
    /// The address an administrator last opened MatGit at while no public address is set. Work without a request of a browser (a push over SSH: its webhooks and
    /// mails) takes it for its links. Only from administrators, since anybody can send another <c>Host</c>.
    /// </summary>
    public string? SeenUrl { get; set; }

    /// <summary>Only signed-in people see anything (public repositories too).</summary>
    public bool RequireSignIn { get; set; }

    /// <summary>People may create organizations (else only administrators).</summary>
    public bool UsersCreateOrganizations { get; set; } = true;

    /// <summary>The branch a new repository starts with.</summary>
    public string DefaultBranch { get; set; } = "main";

    /// <summary>An import may read from addresses in the local network (off: only addresses on the internet, so nobody reads the services next to MatGit).</summary>
    public bool ImportFromLocalNetwork { get; set; }

    /// <summary>
    /// The hosts a webhook may post to although they are in the local network (a CI next to MatGit: <c>jenkins</c>, <c>ci.home.lan</c>, <c>10.0.0.5</c>), one per line,
    /// while <see cref="ImportFromLocalNetwork"/> is off; null = none.
    /// </summary>
    public string? WebhookHosts { get; set; }

    /// <summary>The port of SSH in the clone addresses, when people reach it at another one than MatGit listens on (22 behind a router); null = that one.</summary>
    public int? SshPort { get; set; }

    public DateTime? LastMaintenanceDate { get; set; }
}
