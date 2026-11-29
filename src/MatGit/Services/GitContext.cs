using MatGit.Data;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using MatGit.Services.Mail;

namespace MatGit.Services;

/// <summary>
/// What the business layer works with: the database, the repositories on disk, the mail (null in tests and background work without it), the public address of the
/// installation (for clone addresses and the links in mails and payloads), the queue of the webhooks (null where nothing is delivered: a delivery waits in the
/// database then, and the queue sends it when it starts) and where git over SSH is reached (null while sshd does not run). Every function of the business layer
/// takes it with the <see cref="Actor"/>.
/// </summary>
public sealed record GitContext(AppDbContext Db, RepositoryStore Store, MailService? Mail = null, string BaseUrl = "", WebhookQueue? Hooks = null,
    SshAddress? Ssh = null)
{
    public string PathOf(long repositoryId) => Store.PathOf(repositoryId);

    /// <summary>The clone address of a repository over SSH (<c>ssh://git@host:7022/owner/repo.git</c>), or empty while git over SSH does not run.</summary>
    public string SshUrlOf(string fullName) => Ssh is null ? string.Empty : SshServer.CloneUrl(BaseUrl, Ssh.User, Ssh.Port, fullName);
}

/// <summary>Where git over SSH is reached: the user and the port of the clone addresses (the host is the one of the public address).</summary>
public sealed record SshAddress(string User, int Port);
