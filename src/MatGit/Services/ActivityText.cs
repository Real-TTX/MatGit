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
}
