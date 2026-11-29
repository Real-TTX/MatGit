using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record LabelRow(long Id, string Name, string Colour, string? Description, int OpenIssues, int Issues);

/// <summary>The labels of a repository: everybody who reads it sees them, people who may write change them.</summary>
public static class Labels
{
    /// <summary>The labels a repository can start with (Add the usual labels).</summary>
    public static readonly IReadOnlyList<(string Name, string Colour, string De, string En)> Defaults =
    [
        ("bug", "#d73a4a", "Etwas funktioniert nicht", "Something does not work"),
        ("enhancement", "#1f75cb", "Neue Funktion oder Verbesserung", "New feature or improvement"),
        ("documentation", "#0e7c86", "Dokumentation", "Documentation"),
        ("question", "#8250df", "Eine Frage", "A question"),
        ("duplicate", "#6b7280", "Gibt es schon", "Already reported"),
        ("wontfix", "#57606a", "Wird nicht umgesetzt", "Will not be done"),
        ("good first issue", "#2da44e", "Gut für den Einstieg", "Good for newcomers"),
    ];

    public static async Task<List<LabelRow>> ListAsync(GitContext c, RepoView repo, string? search, CancellationToken ct = default)
    {
        var query = c.Db.Labels.AsNoTracking().Where(l => l.RepositoryId == repo.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = Owners.Like(search);
            query = query.Where(l => EF.Functions.ILike(l.Name, pattern) || EF.Functions.ILike(l.Description ?? string.Empty, pattern));
        }

        return await query.OrderBy(l => l.Name)
            .Select(l => new LabelRow(l.Id, l.Name, l.Colour, l.Description,
                c.Db.IssueLabels.Count(x => x.LabelId == l.Id && !x.Issue!.IsClosed), c.Db.IssueLabels.Count(x => x.LabelId == l.Id)))
            .ToListAsync(ct);
    }

    public static async Task<List<LabelView>> AllAsync(AppDbContext db, long repoId, CancellationToken ct = default)
        => await db.Labels.AsNoTracking().Where(l => l.RepositoryId == repoId).OrderBy(l => l.Name)
            .Select(l => new LabelView(l.Id, l.Name, l.Colour, l.Description)).ToListAsync(ct);

    public static async Task<LabelView?> GetAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => await c.Db.Labels.AsNoTracking().Where(l => l.RepositoryId == repo.Id && l.Id == id)
            .Select(l => new LabelView(l.Id, l.Name, l.Colour, l.Description)).FirstOrDefaultAsync(ct);

    /// <summary>Creates or changes a label (people who may write). Answers its id or the errors.</summary>
    public static async Task<(long? Id, List<FieldError> Errors)> SaveAsync(GitContext c, Actor actor, RepoView repo, long? id, string name, string colour, string description,
        CancellationToken ct = default)
    {
        if (!repo.CanWrite)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var errors = new List<FieldError>();
        name = (name ?? string.Empty).Trim();
        if (name.Length is 0 or > 50)
        {
            errors.Add(new FieldError("Name", Text.T("Common.NameRequired")));
        }
        else if (await c.Db.Labels.AnyAsync(l => l.RepositoryId == repo.Id && l.Name.ToLower() == name.ToLower() && l.Id != id, ct))
        {
            errors.Add(new FieldError("Name", Text.T("Labels.Taken")));
        }

        colour = (colour ?? string.Empty).Trim().ToLowerInvariant();
        if (!Ui.IsColour(colour))
        {
            errors.Add(new FieldError("Colour", Text.T("Labels.Colour.Invalid")));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        Label label;
        if (id is { } existing)
        {
            label = await c.Db.Labels.FirstOrDefaultAsync(l => l.Id == existing && l.RepositoryId == repo.Id, ct) ?? throw new InvalidOperationException("No such label.");
        }
        else
        {
            label = new Label { RepositoryId = repo.Id };
            c.Db.Labels.Add(label);
        }

        label.Name = name;
        label.Colour = colour;
        label.Description = Repositories.Clean(description, 200);
        await c.Db.SaveChangesAsync(ct);
        return (label.Id, []);
    }

    public static async Task<bool> DeleteAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => repo.CanWrite && await c.Db.Labels.Where(l => l.Id == id && l.RepositoryId == repo.Id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>Adds the usual labels that the repository does not have yet.</summary>
    public static async Task<int> AddDefaultsAsync(GitContext c, RepoView repo, CancellationToken ct = default)
    {
        if (!repo.CanWrite)
        {
            return 0;
        }

        var have = (await c.Db.Labels.Where(l => l.RepositoryId == repo.Id).Select(l => l.Name.ToLower()).ToListAsync(ct)).ToHashSet();
        var added = 0;
        foreach (var (name, colour, de, en) in Defaults.Where(d => !have.Contains(d.Name)))
        {
            c.Db.Labels.Add(new Label { RepositoryId = repo.Id, Name = name, Colour = colour, Description = Languages.IsGerman ? de : en });
            added++;
        }

        await c.Db.SaveChangesAsync(ct);
        return added;
    }
}
