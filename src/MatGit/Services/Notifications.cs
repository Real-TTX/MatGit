using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Mail;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>
/// Mails about what happens in an issue or a pull request, through MatSMTP (only when it is connected): to the people who take part (the author, the assignee and
/// everybody who commented), never to the one who did it, only to people who want them (<see cref="User.EmailNotifications"/>), who still read the repository and
/// whose address is real. Each mail is written in the language of its reader.
/// </summary>
public static class Notifications
{
    public static async Task IssueEventAsync(GitContext c, Actor actor, RepoView repo, long issueId, string what, string? text, CancellationToken ct)
    {
        if (c.Mail is not { IsConfigured: true } mail)
        {
            return;
        }

        var issue = await c.Db.Issues.AsNoTracking().Where(i => i.Id == issueId).Select(i => new { i.Number, i.Title, i.IsPull, i.AuthorId, i.AssigneeId }).FirstOrDefaultAsync(ct);
        if (issue is null)
        {
            return;
        }

        var people = await c.Db.IssueComments.AsNoTracking().Where(x => x.IssueId == issueId && x.AuthorId != null).Select(x => x.AuthorId!.Value).Distinct().ToListAsync(ct);
        if (issue.AuthorId is { } author)
        {
            people.Add(author);
        }

        if (issue.AssigneeId is { } assignee)
        {
            people.Add(assignee);
        }

        var ids = people.Distinct().Where(id => id != actor.UserId).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var row = await c.Db.Repositories.AsNoTracking().Include(r => r.Owner).FirstAsync(r => r.Id == repo.Id, ct);
        var readers = await c.Db.Users.AsNoTracking().Include(u => u.Owner).Where(u => ids.Contains(u.Id) && u.IsActive && u.EmailNotifications).ToListAsync(ct);
        var url = $"{c.BaseUrl.TrimEnd('/')}{repo.Url}/{(issue.IsPull ? "pulls" : "issues")}/{issue.Number}";
        foreach (var reader in readers)
        {
            if (reader.Email.EndsWith("@" + ExternalSignIn.PlaceholderDomain, StringComparison.Ordinal)
                || await Permissions.RepositoryAsync(c.Db, Actor.Of(reader, reader.Owner!.Name), row, row.Owner!, ct) < AccessLevel.Read)
            {
                continue;
            }

            var language = Languages.Normalize(reader.Language);
            var (subject, body) = Languages.In(language, () =>
            {
                var head = $"[{repo.FullName}] {issue.Title} (#{issue.Number})";
                var lines = new List<string> { Text.T("Mail.Event", actor.DisplayName ?? actor.Name, what), string.Empty };
                if (!string.IsNullOrWhiteSpace(text))
                {
                    lines.Add(text.Length > 4000 ? text[..4000] + " …" : text);
                    lines.Add(string.Empty);
                }

                lines.Add(url);
                lines.Add(string.Empty);
                lines.Add("-- ");
                lines.Add(Text.T("Mail.Footer"));
                return (head, string.Join('\n', lines));
            });
            mail.Enqueue(new OutgoingMail(reader.Email, reader.DisplayName, subject, body));
        }
    }
}
