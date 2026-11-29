using MatGit.Data;

namespace MatGit.Services;

/// <summary>What the pages need to know about the signed-in person, read once per request from the session (no query of its own).</summary>
public sealed record UserSnapshot(long Id, string Email, string DisplayName, UserRole Role, string Theme, string Scheme, string TimeZone, string Language, long OwnerId, string UserName);

/// <summary>The signed-in user of the request. Background work and git over HTTP have none (<see cref="Id"/> is <c>null</c>).</summary>
public sealed class CurrentUser(IHttpContextAccessor accessor)
{
    public const string ItemKey = "MatGit.User";

    /// <summary>Set by git over HTTP: the person a token or a password belongs to (the audit columns name them).</summary>
    public long? ActingUserId { get; set; }

    public UserSnapshot? Snapshot => accessor.HttpContext?.Items[ItemKey] as UserSnapshot;

    public bool IsAuthenticated => Snapshot is not null;

    public long? Id => Snapshot?.Id ?? ActingUserId;

    /// <summary>The id of the signed-in person; throws when there is none (only call it behind the sign-in).</summary>
    public long RequiredId => Snapshot?.Id ?? throw new InvalidOperationException("No signed-in user.");

    public bool IsAdmin => Snapshot?.Role == UserRole.Admin;

    public string DisplayName => Snapshot?.DisplayName ?? string.Empty;

    public string TimeZone => Snapshot?.TimeZone ?? "Europe/Berlin";

    public DateOnly Today => Dates.Today(TimeZone);

    public string RoleName => Localization.Text.T(Snapshot?.Role == UserRole.Admin ? "Common.Role.Admin" : "Common.Role.User");

    /// <summary>The person as the business layer knows them (or nobody).</summary>
    public Actor Actor => Snapshot is { } s ? Actor.Of(s) : Actor.Anonymous;
}

/// <summary>
/// Who acts: a person (by their account, maybe through a token that only reads), the installation itself (housekeeping, the platform API) or nobody (a visitor). The
/// business layer decides everything from this (<see cref="Permissions"/>), never from the page.
/// </summary>
public sealed record Actor(long? UserId, bool IsAdmin, string Name, bool ReadOnly = false, long? OwnerId = null, string? Email = null, string? DisplayName = null)
{
    public static readonly Actor Anonymous = new(null, false, "anonymous", true);

    /// <summary>The installation itself (housekeeping, the platform API): may do what an administrator may.</summary>
    public static Actor System(string name) => new(null, true, name);

    public bool IsSignedIn => UserId is not null;

    public static Actor Of(UserSnapshot s) => new(s.Id, s.Role == UserRole.Admin, s.UserName, false, s.OwnerId, s.Email, s.DisplayName);

    public static Actor Of(User u, string userName, bool readOnly = false)
        => new(u.Id, u.Role == UserRole.Admin, userName, readOnly, u.OwnerId, u.Email, u.DisplayName);
}
