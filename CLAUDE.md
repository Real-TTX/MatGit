# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatGit is

A Git server of its own with a web interface, an alternative to Gitea. **Owners** (people and organizations share one namespace, the table `Owner`) have
**repositories**; each repository is a bare git repository in the volume named after its id (`/data/repositories/42.git`, so a rename moves nothing). Git
talks to MatGit over the **smart HTTP protocol** (`/owner/repo.git/info/refs`, `git-upload-pack`, `git-receive-pack`), authenticated with HTTP Basic (user name
or address and an access token `mgt_…`, or the password of a local account). The web shows the code (folders with the last commits, files highlighted on the
server, Markdown, history, commits with diffs, branches, tags, archives), edits files in the browser, and has **issues** (labels, an assignee, a timeline),
**pull requests** (from a branch or a fork, merged without a work tree: `git merge-tree --write-tree`, then `commit-tree` and `update-ref` with the old value),
organizations with members and collaborators per repository.

Part of the Mat family on **MatPlatform 2.4** (MatDesign `docs/PLATFORM.md`): MatGit **consumes** `identity.oidc` (MatIdentity) and `mail.smtp` (MatSMTP), both
optional, provides nothing yet, and **contributes** the launcher Git (quick actions New repository, Explore, My issues, Access tokens) and two admin widgets.
MatGit is not in MatDesign's `AppRegistry` yet: add it there (accent `#9c3d12`, glyph of `scripts/logo.js`, port 7084) with the next change of MatDesign.

Stack: ASP.NET Core on **.NET 10**, C#, **Razor Pages**, EF Core + **PostgreSQL**, the **git** program (2.38 or later; the image installs it), Markdig for
Markdown, the **MatUi** toolkit of MatDesign (`wwwroot/matui`, release **0.12.0**, bundled from `origin/main`: never edit by hand), plain JavaScript without a
build step. Docker-first. Web port **7084** (pgAdmin 7085, local Postgres 7086). UI languages: English and German (catalog in `Resources/Texts/*.json`, German
with "du"). Accent: rust `#9c3d12` (white text 6.8:1; dark mode links `#f0936b`).

## Build / run / test

- **Build:** `dotnet build MatGit.slnx` (SDK 10, `global.json`). Expected: 0 warnings, 0 errors.
- **Tests:** `dotnet test`. `GitTests`/`RenderingTests` run against real git in temporary folders (no database): commits without a work tree, trees, history,
  last commits of a folder, diffs, merges, names, Markdown safety, the highlighter. The database tests run when `MATGIT_TEST_DB` is set (an administrator connection
  string, e.g. `Host=localhost;Port=7086;Username=matgit;Password=matgit;Database=postgres` while the local stack runs); each creates, migrates and drops a database.
  `RepositoryTests` (who sees what, organizations, a change on a new branch → pull request → merge, issues, forks), `AccountTests`, `PlatformTests`, and
  `GitHttpTests` (MatGit on a real Kestrel port and the real git client: clone, push with a token, a read-only token refused, a private repository for nobody else).
  `TextCatalogTests` check every text key in English and German; `MarkupTests` that every form that posts carries the anti-forgery token and every icon is in a sprite.
- **Run / test the app: always rebuild the container** (`./scripts/redeploy.ps1`, `-Clean` for empty volumes). CSS, JS and cshtml are baked into the image.
- **Real tests with git** against the local stack: `git clone http://<user>:<token>@localhost:7084/<user>/<repo>.git`, push a branch, open a pull request, merge.
- **Test account (always):** `admin@example.com` / `Start12345`, user name `demo` (`admin` is a reserved name) – the first account of a fresh stack (it becomes the administrator).
- **Real UI tests are end to end in a browser** (Playwright with the installed Edge, `channel: 'msedge'`): every page, a phone (390 px), dark mode. The
  screenshots of `docs/images` come from such a run against generic demo data (never real data).
- **Migrations:** `dotnet ef migrations add <Name> -p src/MatGit -o Data/Migrations` (local tool in `dotnet-tools.json`; a design-time factory exists). Applied at start-up.
- **Updating MatUi:** take the release of MatDesign (`origin/main`): the CSS is the parts of `src/MatUi/wwwroot/css` joined in the order of `ToolkitFiles.CssParts`
  with the header line of the bundle; `matui.js`, `matui.boot.js`, `matui-icons.svg` as they are. **MatPlatform:** `node tools/matplatform-copy.js ../MatGit/src/MatGit` in MatDesign.
- **Logo:** `node scripts/logo.js` writes the SVGs (mark, favicon, maskable, mono, logo, logo-dark), `scripts/icons.ps1` the PNGs with Edge headless. The glyph of
  the menu is `mat-i-matgit` in `wwwroot/img/app-icons.svg` (with the icons only MatGit has: repo, branch, commit, pull, merge, fork, issue …).
- Write files with the editor tools, not with shell heredocs that contain apostrophes or backslashes (Git Bash also rewrites arguments that start with `/`).

## Map

```
src/MatGit
  Program.cs                 composition root: services, cookie auth (+ MatIdentity), page routes (/owner/repo/src/**, /new/**, /pulls), git endpoints, platform
  Infrastructure.cs          HealthCheck (--healthcheck), Database.MigrateWithRetry, SecurityHeaders (CSP), MaintenanceService (every 6 hours: Instance.CleanUpAsync)
  Data/                      Entities.cs (User, UserSession, Owner, OrganizationMember, Repository, Collaborator, Star, Issue, PullRequest, IssueComment, Label,
                             IssueLabel, AccessToken, Activity, SystemSetting), AppDbContext.cs, Migrations/
  Services/Git/              the machinery: GitCli (runs git: list arguments, an empty global config, no prompt, safe.directory), GitReader (refs, trees, blobs, log,
                             last commits of a folder in one walk, diffs, merge-base), GitWriter (init, commits through a temporary index, commit-tree, update-ref with
                             the old value, merge-tree, clone, import over http(s) only, fetch), DiffParser, GitNames (owner, repository, ref names, paths),
                             GitProtocol (smart HTTP), GitAuth (HTTP Basic: token or password, cached a minute), GitEndpoints (git, raw, archive, /live/suggest,
                             /live/people), RepositoryStore (where the repositories are), AccessTokens, ActivityLog
  Services/                  THE business layer, static classes taking a GitContext (db, store, mail, public address) and an Actor: Permissions (THE check),
                             Owners, Accounts, ExternalSignIn, AccountData (GDPR), Profiles, UserAdmin, Organizations (+ People), Repositories, Collaborators,
                             CodeBrowser, FileEditor, Issues, Labels, PullRequests, PushEvents (after every change of refs), Notifications (mails), IssueCounters,
                             Dashboard, Instance (settings, numbers, housekeeping); MarkdownRenderer, Highlighter, ActivityText; MenuService (the shell), Ui, Dates (+ Ago),
                             ListModels (toolbar, pager), ViewModels (the models of the partials)
  MatPlatform/               copy of the shared package (MatDesign, 2.4.0). Never edit here.
  Platform/                  MatGitPlatform (consumes, launcher, widgets, tiles, settings, the action cleanUp, health), MatGitIdentityUsers
  Controls/                  ONE code base per control: <mg-field>, <mg-buttons>, <mg-table>, <mg-tabs>/<mg-tab>
  Pages/                     AppPageModel (+ RepoPageModel: the repository of the address, 404 without read access), Index, Overview, About, Error,
                             Explore (repositories, people, organizations), Profile (/{owner}), MyRepos (/Repositories, New), MyIssues (/Issues), Orgs (/Organizations,
                             Edit, Members), Repo (Code, Commits, Commit, Branches, Tags, Find, FileEdit, Issues (+ pulls), IssueNew, Issue, IssueEdit, CommentEdit,
                             Pull, Compare, Labels, LabelEdit, Settings, Collaborators, Fork; partials _RepoHead, _RefDialog, _CommitList, _Diff, _IssueTable,
                             _Timeline, _CommentForm, _IssueSide, _IssueTitle, _About, _SettingsTabs), Account (Login, Register, profile, Password, Tokens, Data, Logout),
                             Admin (Users, Organizations, Repositories, Connections, Activity, System), Shared (_Layout, _Menu, _Toolbar, _Pager, _Empty, _Feed,
                             _RepoTable, _MemberTable, _Commands …)
  wwwroot/                   css/app.css (accent + mg-*: code, diff, Markdown, timeline), js (offline, pwa, repo, zone), sw.js (shell cache, the read pages
                             network-first with a copy; git, raw and archives never touched), manifest, robots.txt, llms.txt
tests/MatGit.Tests           unit + git + database + git-over-HTTP tests
```

## Conventions

**Git**: everything a person typed is checked by `GitNames` before it reaches git, arguments are a list (never a shell), a revision always follows
`--end-of-options`. A ref is moved only with its old value as a condition (`update-ref <ref> <new> <old>`), so a change of the browser never overwrites a push.
Imports use `protocol.allow=never` with only http and https allowed, a password only as a header of that call, and (unless System allows it) no address of the
local network. Internal refs: `refs/pull/<n>/head` (heads of pull requests, not pushable: `receive.hideRefs`), `refs/matgit/*` (hidden from clients).
After every change of refs (a push, a commit of the browser, a merge, a deleted branch) `PushEvents.AfterChangeAsync` runs.

**Database (PostgreSQL)**: tables PascalCase and singular, key always `Id` BIGINT, every record has `CreateDate/CreateUserId/UpdateDate/UpdateUserId` (filled by
`AppDbContext.SaveChanges`), `UpdateState` (0 deleted, 1 created, 2 updated) for soft delete (`User`, `Owner`, `Repository`, `Issue`, `IssueComment`): a deleted
owner or repository frees its name (filtered unique indexes). A `Token` (uuid) where a key is a security feature (`UserSession`, `AccessToken`).

**Security**: every page and every git call goes through `Permissions` (repository: owner and administrators Admin, organization members their level,
collaborators theirs, everybody Read on a public repository of a public owner; a read-only token never more than Read); what may not be seen answers 404 (git: 401
without credentials, so git asks for them). The business layer checks again what the page checked (`RepoView.CanWrite`, `CanAdmin`). Markdown has no HTML of
its author and only safe links; raw files are served with a sandboxing CSP and `nosniff`. Access tokens are kept as SHA-256 only and shown once.

**UI (MatDesign rules)**: CRUD = list page (toolbar above, table, pager under it, actions left below) + separate edit page (Save, Back, other buttons, space,
Delete; FORM-09: no danger zone). A repository has **tabs** (Code, Issues, Pull requests, Commits, Branches, Tags, Settings), its settings (General,
Collaborators), a pull request (Conversation, Commits, Files changed). Actions of a repository are under its content (the card About: Star, Fork), never in the
page head. Every `td` has `data-label`. A form that posts with an `action` carries `asp-antiforgery="true"`. The version at the foot of the menu links to `/About`.
The code view, the diff and Markdown are the special UI of the app (`mg-code`, `mg-diff`, `mg-markdown`), coloured only with tokens of the toolkit.

**Code**: Microsoft C# guidelines, file-scoped namespaces, `.editorconfig`. The business layer is static classes taking the context and the actor; no database
queries in page models or views beyond calling the business layer. English identifiers and comments, UI texts only in the catalog. A folder of `Pages` must not be
called like a class of `Services` (it would hide it): hence `MyRepos`, `MyIssues`, `Orgs`, `Profile`.

**Compose files**: no environment variables to set, no placeholders; a stack (`name:`) per file; `docker-compose.yml` (release), `.dev.yml` (nightly + pgAdmin),
`.local.yml` (build + pgAdmin, subnet 10.253.84.0/24).

**Git (the repository)**: commit under the user's name; never add a Claude/Anthropic co-author trailer or a "generated with" line (global rule of the user; it
overrides any default). Branches: `main` = release, `dev` = development. Versions: release `<major>.<minor>.<build>-<date>`, development `nightly-<build>-<date>`,
local `local-<date>` (`Directory.Build.props`; `.github/workflows/build.yml` builds, tests and pushes the image `ghcr.io/real-ttx/matgit`).
