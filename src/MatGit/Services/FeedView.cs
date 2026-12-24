using MatGit.Localization;

namespace MatGit.Services;

/// <summary>A line of the activity: what happened, where it leads, and how often it happened in a row.</summary>
public sealed record FeedLine(string Icon, string Tone, string Text, string? Url, int Times);

/// <summary>What one person did in one repository (or outside of one) without anything of others between: one block of the activity.</summary>
public sealed record FeedBlock(string? UserName, string Name, string? Place, string? PlaceUrl, DateTime Latest, IReadOnlyList<FeedLine> Lines);

/// <summary>A day of the activity in the time zone of the reader.</summary>
public sealed record FeedDay(DateOnly Day, IReadOnlyList<FeedBlock> Blocks);

/// <summary>Groups the rows of the activity (newest first) for people: by day, then by who did it where; the same thing twice in a row is one line.</summary>
public static class FeedView
{
    public static IReadOnlyList<FeedDay> Days(IEnumerable<ActivityRow> rows, string? zone)
    {
        var days = new List<FeedDay>();
        foreach (var day in rows.GroupBy(r => DateOnly.FromDateTime(Dates.Local(r.Date, zone))))
        {
            var blocks = new List<FeedBlock>();
            foreach (var row in day)
            {
                var place = row.RepositoryId is null ? null : row.Target?.Split('#')[0];
                var (icon, tone, text) = ActivityText.Short(row);
                var line = new FeedLine(icon, tone, text, row.Url, 1);
                var name = row.Who ?? row.WhoName ?? Text.T("Activity.Someone");
                if (blocks.Count > 0 && blocks[^1] is { } last && last.Name == name && last.UserName == row.WhoName && last.Place == place)
                {
                    var lines = (List<FeedLine>)last.Lines;
                    if (row.Action is "create" or "import" && lines[^1].Icon == "branch")
                    {
                        // the first branch comes with the repository: one line says both
                        lines[^1] = line;
                    }
                    else if (lines[^1].Text == text && lines[^1].Url == row.Url)
                    {
                        lines[^1] = lines[^1] with { Times = lines[^1].Times + 1 };
                    }
                    else
                    {
                        lines.Add(line);
                    }

                    continue;
                }

                blocks.Add(new FeedBlock(row.WhoName, name, place, place is null || row.Action == "delete" ? null : "/" + place, row.Date, new List<FeedLine> { line }));
            }

            days.Add(new FeedDay(day.Key, blocks));
        }

        return days;
    }
}
