using MatGit.Localization;
using MatGit.Services;

namespace MatGit.Pages;

/// <summary>The tools of every list of repositories (Explore, my repositories, the page of an owner, the administration): the same search, filter and sort everywhere.</summary>
public static class RepoListing
{
    public const int PageSize = 25;

    /// <summary>The criteria of the query string (<c>q</c>, <c>kind</c>, <c>sort</c>, <c>dir</c>, <c>page</c>).</summary>
    public static RepoCriteria Criteria(HttpRequest request, long? ownerId = null, bool onlyMine = false)
    {
        var kind = ListQuery.Text(request, "kind") is "public" or "private" or "fork" or "source" or "archived" ? ListQuery.Text(request, "kind") : null;
        var sort = ListQuery.Text(request, "sort") is "name" or "stars" or "size" or "created" or "updated" ? ListQuery.Text(request, "sort")! : "updated";
        var desc = ListQuery.Descending(request, sort is "updated" or "stars" or "size" or "created");
        var starred = ListQuery.Text(request, "starred") == "1";
        return new RepoCriteria(ListQuery.Text(request, "q"), ownerId, kind, sort, desc, ListQuery.Page(request), PageSize, onlyMine, starred);
    }

    public static ToolbarModel Toolbar(string id, string action, RepoCriteria criteria, RepoList list, IReadOnlyDictionary<string, string?>? keep = null)
        => new()
        {
            Id = id,
            Action = action,
            Label = Text.T("Repos.Title"),
            Search = criteria.Search,
            SearchField = true,
            SearchPlaceholder = Text.T("Repos.Search"),
            Filters =
            [
                new FilterField("kind", Text.T("Repos.Kind"),
                [
                    new("public", Text.T("Repos.Public")), new("private", Text.T("Repos.Private")), new("source", Text.T("Repos.Sources")),
                    new("fork", Text.T("Repos.Forks")), new("archived", Text.T("Repos.Archived")),
                ], criteria.Kind),
            ],
            SortOptions =
            [
                new("updated", Text.T("Repos.Sort.Updated")), new("name", Text.T("Common.Name")), new("stars", Text.T("Repos.Stars")),
                new("created", Text.T("Repos.Created")), new("size", Text.T("Repos.Size")),
            ],
            Sort = criteria.Sort,
            Descending = criteria.Descending,
            DefaultSort = "updated",
            DefaultDescending = true,
            Total = list.Total,
            Matching = list.Matching,
            Noun = Text.T("Repos.Many"),
            NounOne = Text.T("Repos.One"),
            Keep = keep ?? (criteria.Starred ? new Dictionary<string, string?> { ["starred"] = "1" } : new Dictionary<string, string?>()),
        };
}
