using MatGit.Localization;

namespace MatGit.Services;

/// <summary>An entry of the activity in words, with its icon: "matthias pushed 3 commits to main", "anna opened #12 Login fails".</summary>
public static class ActivityText
{
    public static (string Icon, string Text) Describe(ActivityRow a)
    {
        var who = a.WhoName ?? a.Who ?? Text.T("Activity.Someone");
        var target = a.Target ?? string.Empty;
        switch (a.Action)
        {
            case "push":
                var parts = (a.Detail ?? string.Empty).Split('|');
                var name = parts.ElementAtOrDefault(0) ?? string.Empty;
                var what = parts.ElementAtOrDefault(1) ?? string.Empty;
                return what switch
                {
                    "branch.created" => ("branch", Text.T("Feed.BranchCreated", who, name, target)),
                    "branch.deleted" => ("trash", Text.T("Feed.BranchDeleted", who, name, target)),
                    "tag.created" => ("tag", Text.T("Feed.TagCreated", who, name, target)),
                    "tag.deleted" => ("trash", Text.T("Feed.TagDeleted", who, name, target)),
                    _ when what.StartsWith("commits:", StringComparison.Ordinal) => ("upload", Text.T("Feed.Pushed", who, what["commits:".Length..], name, target)),
                    _ => ("upload", Text.T("Feed.PushedSome", who, name, target)),
                };
            case "create":
                return ("repo", Text.T("Feed.Created", who, target));
            case "import":
                return ("download", Text.T("Feed.Imported", who, target));
            case "fork":
                return ("fork", Text.T("Feed.Forked", who, a.Detail ?? string.Empty, target));
            case "rename":
                return ("edit", Text.T("Feed.Renamed", who, a.Detail ?? string.Empty, target));
            case "delete":
                return ("trash", Text.T("Feed.Deleted", who, target));
            case "issue.open":
                return ("issue", Text.T("Feed.IssueOpened", who, target, a.Detail ?? string.Empty));
            case "issue.close":
                return ("issue-closed", Text.T("Feed.IssueClosed", who, target, a.Detail ?? string.Empty));
            case "issue.reopen":
                return ("issue", Text.T("Feed.IssueReopened", who, target, a.Detail ?? string.Empty));
            case "pull.open":
                return ("pull", Text.T("Feed.PullOpened", who, target, a.Detail ?? string.Empty));
            case "pull.merge":
                return ("merge", Text.T("Feed.PullMerged", who, target, a.Detail ?? string.Empty));
            case "pull.close":
                return ("pull-closed", Text.T("Feed.PullClosed", who, target, a.Detail ?? string.Empty));
            case "comment":
                return ("message-square", Text.T("Feed.Commented", who, target));
            case "branch.delete":
                return ("trash", Text.T("Feed.BranchDeleted", who, a.Detail ?? string.Empty, target));
            case "file.edit":
                return ("edit", Text.T("Feed.FileEdited", who, a.Detail ?? string.Empty, target));
            case "collaborator":
                return ("users", Text.T("Feed.Collaborator", who, a.Detail ?? string.Empty, target));
            case "org.create":
                return ("users", Text.T("Feed.OrgCreated", who, target));
            case "org.member":
                return ("users", Text.T("Feed.OrgMember", who, a.Detail ?? string.Empty, target));
            case "branch.rule":
                return ("shield", Text.T("Feed.BranchRule", who, a.Detail ?? string.Empty, target));
            case "check.source":
                return ("key", Text.T("Feed.CheckSource", who, a.Detail ?? string.Empty, target));
            case "check.source.delete":
                return ("trash", Text.T("Feed.CheckSourceDeleted", who, a.Detail ?? string.Empty, target));
            default:
                return ("activity", $"{who}: {a.Action} {target}".Trim());
        }
    }

    /// <summary>An entry inside a block that names the person and the repository already: "Pushed 3 commits to main", "Opened #12: Login fails". Tone: ok, info, error or empty.</summary>
    public static (string Icon, string Tone, string Text) Short(ActivityRow a)
    {
        var target = a.Target ?? string.Empty;
        var detail = a.Detail ?? string.Empty;
        var number = target.Contains('#', StringComparison.Ordinal) ? target[target.IndexOf('#', StringComparison.Ordinal)..] : target;
        switch (a.Action)
        {
            case "push":
                var parts = detail.Split('|');
                var name = parts[0];
                var what = parts.ElementAtOrDefault(1) ?? string.Empty;
                return what switch
                {
                    "branch.created" => ("branch", string.Empty, Text.T("Feed.Short.BranchCreated", name)),
                    "branch.deleted" => ("trash", string.Empty, Text.T("Feed.Short.BranchDeleted", name)),
                    "tag.created" => ("tag", string.Empty, Text.T("Feed.Short.TagCreated", name)),
                    "tag.deleted" => ("trash", string.Empty, Text.T("Feed.Short.TagDeleted", name)),
                    "commits:1" => ("commit", string.Empty, Text.T("Feed.Short.PushedOne", name)),
                    _ when what.StartsWith("commits:", StringComparison.Ordinal) => ("commit", string.Empty, Text.T("Feed.Short.Pushed", what["commits:".Length..], name)),
                    _ => ("commit", string.Empty, Text.T("Feed.Short.PushedSome", name)),
                };
            case "create":
                return ("repo", string.Empty, Text.T("Feed.Short.Created"));
            case "import":
                return ("download", string.Empty, Text.T("Feed.Short.Imported"));
            case "fork":
                return ("fork", string.Empty, Text.T("Feed.Short.Forked", detail));
            case "rename":
                return ("edit", string.Empty, Text.T("Feed.Short.Renamed", detail));
            case "issue.open":
                return ("issue", "ok", Text.T("Feed.Short.Opened", number, detail));
            case "issue.close":
                return ("issue-closed", string.Empty, Text.T("Feed.Short.Closed", number, detail));
            case "issue.reopen":
                return ("issue", "ok", Text.T("Feed.Short.Reopened", number, detail));
            case "pull.open":
                return ("pull", "ok", Text.T("Feed.Short.Opened", number, detail));
            case "pull.merge":
                return ("merge", "info", Text.T("Feed.Short.Merged", number, detail));
            case "pull.close":
                return ("pull-closed", string.Empty, Text.T("Feed.Short.Closed", number, detail));
            case "comment":
                return ("message-square", string.Empty, Text.T("Feed.Short.Commented", number));
            case "branch.delete":
                return ("trash", string.Empty, Text.T("Feed.Short.BranchDeleted", detail));
            case "file.edit":
                return ("edit", string.Empty, Text.T("Feed.Short.FileEdited", detail));
            case "collaborator":
                return ("users", string.Empty, Text.T("Feed.Short.Collaborator", detail));
            case "settings":
                return ("settings", string.Empty, Text.T("Feed.Short.Settings"));
            case "branch.rule":
                return ("shield", string.Empty, Text.T("Feed.Short.BranchRule", detail));
            case "check.source":
                return ("key", string.Empty, Text.T("Feed.Short.CheckSource", detail));
            case "check.source.delete":
                return ("trash", string.Empty, Text.T("Feed.Short.CheckSourceDeleted", detail));
            case "delete":
                return ("trash", string.Empty, Text.T("Feed.Short.Deleted", target));
            case "org.create":
                return ("users", string.Empty, Text.T("Feed.Short.OrgCreated", target));
            case "org.member":
                return ("users", string.Empty, Text.T("Feed.Short.OrgMember", detail, target));
            default:
                var key = "Activity.Action." + a.Action;
                return ("activity", string.Empty, $"{(TextCatalog.Entries.ContainsKey(key) ? Text.T(key) : a.Action)} {target}".Trim());
        }
    }
}
