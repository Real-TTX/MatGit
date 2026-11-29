using MatGit.Data;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using MatGit.Services.Mail;

namespace MatGit.Services;

/// <summary>
/// What the business layer works with: the database, the repositories on disk, the mail (null in tests and background work without it), the public address of the
/// installation (for clone addresses and the links in mails and payloads) and the queue of the webhooks (null where nothing is delivered: a delivery waits in the
/// database then, and the queue sends it when it starts). Every function of the business layer takes it with the <see cref="Actor"/>.
/// </summary>
public sealed record GitContext(AppDbContext Db, RepositoryStore Store, MailService? Mail = null, string BaseUrl = "", WebhookQueue? Hooks = null)
{
    public string PathOf(long repositoryId) => Store.PathOf(repositoryId);
}
