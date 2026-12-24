# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatGit is

A Git server of its own with a web interface, an alternative to Gitea. **Owners** (people and organizations share one namespace, the table `Owner`) have
**repositories**; each repository is a bare git repository in the volume named after its id (`/data/repositories/42.git`, so a rename moves nothing). Git
talks to MatGit over the **smart HTTP protocol** (`/owner/repo.git/info/refs`, `git-upload-pack`, `git-receive-pack`), authenticated with HTTP Basic (user name
or address and an access token `mgt_…`, or the password of a local account), and over **SSH** (OpenSSH's sshd on port 7022, `ssh://git@host:7022/owner/repo.git`,
signed in by the person's public keys). The web shows the code (folders with the last commits, files highlighted on the
server, Markdown, history, commits with diffs, branches, tags, archives), edits files in the browser, and has **issues** (labels, an assignee, a timeline),
**pull requests** (from a branch or a fork, merged without a work tree: `git merge-tree --write-tree`, then `commit-tree` and `update-ref` with the old value),
organizations with members and collaborators per repository. **Webhooks** per repository (push, issues, pull_request, issue_comment, status; JSON in the shapes of
Gitea, signed with HMAC-SHA256, delivered in the background) and a **REST API** under `/api/v1` modelled on the Gitea API (so `tea` works) let CI systems and tools
in. CI systems report **checks** (the commit status API of Gitea and GitHub), and **branch rules** (no force push, no deletion, only through pull requests, required
checks before a merge) hold for git over HTTP and SSH (a `pre-receive` hook of MatGit), the browser and merges.

Part of the Mat family on **MatPlatform 2.4** (MatDesign `docs/PLATFORM.md`): MatGit **consumes** `identity.oidc` (MatIdentity) and `mail.smtp` (MatSMTP), both
optional, provides nothing yet, and **contributes** the launcher Git (quick actions New repository, Explore, My issues, Access tokens) and two admin widgets.
MatGit is in MatDesign's `AppRegistry` (accent `#7c5a00`, glyph `commit-graph`, port 7084): the accent comes from `matui.apps.css`, `app.css` sets no colour.

Stack: ASP.NET Core on **.NET 10**, C#, **Razor Pages**, EF Core + **PostgreSQL**, the **git** program (2.38 or later; the image installs it), Markdig for
Markdown, the **MatUi** toolkit of MatDesign (`wwwroot/matui`, release **0.20.0**, bundled from `origin/main`: never edit by hand), plain JavaScript without a
build step. Docker-first. Web port **7084**, git over SSH **7022** (pgAdmin 7085, local Postgres 7086). The image installs `git` and `openssh-server`. UI languages: English and German (catalog in `Resources/Texts/*.json`, German
with "du"). Accent: bronze `#7c5a00` (white text 6.3:1; links are the toolkit's, derived from it; logo tint `#ead8b7`, word mark on dark `#d5a646`). It was rust `#9c3d12` until 2026-12-02, 0.19 from Matcad's rust (MatDesign IDENT-04 asks for 0.45).

## Build / run / test

- **Build:** `dotnet build MatGit.slnx` (SDK 10, `global.json`). Expected: 0 warnings, 0 errors.
- **Tests:** `dotnet test`. `GitTests`/`RenderingTests` run against real git in temporary folders (no database): commits without a work tree, trees, history,
  last commits of a folder, diffs, merges, names, Markdown safety, the highlighter. The database tests run when `MATGIT_TEST_DB` is set (an administrator connection
  string, e.g. `Host=localhost;Port=7086;Username=matgit;Password=matgit;Database=postgres` while the local stack runs); each creates, migrates and drops a database.
  `RepositoryTests` (who sees what, organizations, a change on a new branch → pull request → merge, issues, forks), `AccountTests`, `PlatformTests`,
  `ChecksTests` (patterns and what rules add up to, states, the hosts of webhooks; the `pre-receive` hook against real git without a database, receive-pack run as
  the server runs it; with a database: rules in the browser, a merge held until its required check is a success, a check bound to a source: refused to people, counted only from the source, free again once it is deleted),
  `GitHttpTests` (MatGit on a real Kestrel port and the real git client: clone, push with a token, a read-only token refused, a private repository for nobody else,
  branch rules refusing a force push, a direct push and a deletion),
  `SshKeyTests` (the key parser and fingerprints, the SSH commands of git, the addresses, the sshd configuration; with a database the keys of the people),
  `GitSshTests` (MatGit with its sshd, keys from ssh-keygen, clone and push over SSH, branch rules over SSH): the latter needs `/usr/sbin/sshd` and a user that is not root, so it skips on
  Windows; CI installs openssh-server. To run it here: an SDK container (`mcr.microsoft.com/dotnet/sdk:10.0`) with openssh-server and git, a user of its own,
  the network of the local stack (`--network matgit-local_default`, `MATGIT_TEST_DB` with `Host=db;Port=5432`), the source copied without bin/obj.
  `WebhookTests` (the signature and headers without a database; the payloads of a push, an issue, a comment, a pull request and its merge; the queue posting to a
  real receiver on 127.0.0.1, signed, a 500 kept, the local network refused when System forbids it; 30 days) and `ApiTests` (the whole app through
  `WebApplicationFactory`: tokens, Bearer, Basic, a read-only token, repositories, branches, issues, comments, PATCH of the state, pull requests, statuses (who
  reports, the combined state, a protected branch; a check source's token: its checks only, its repository only, nothing else), 404 for others).
  `TextCatalogTests` check every text key in English and German; `MarkupTests` that every form that posts carries the anti-forgery token and every icon is in a sprite.
- **Run / test the app: always rebuild the container** (`./scripts/redeploy.ps1`, `-Clean` for empty volumes). CSS, JS and cshtml are baked into the image.
- **Real tests with git** against the local stack: `git clone http://<user>:<token>@localhost:7084/<user>/<repo>.git`, push a branch, open a pull request, merge.
  Over SSH: add a public key under Settings → SSH keys, then `GIT_SSH_COMMAND="ssh -i <key> -o IdentitiesOnly=yes" git clone ssh://git@localhost:7022/<user>/<repo>.git`
  (`ssh -T -p 7022 git@localhost` greets the person).
- **Webhooks end to end:** a receiver on the machine (a few lines of Node that log `X-MatGit-Event` and check the signature), System → "Imports and webhooks in the
  local network" on, a webhook to `http://127.0.0.1:<port>/…` with a secret; push, open and comment issues, merge a pull request, watch the deliveries.
  Two MatGit instances on `localhost` (different ports) share their cookies: use `127.0.0.1` for the second one.
- **Checks end to end:** a token that writes, a branch rule on Settings → Branches (e.g. main: only through pull requests, `ci/build` required), a branch pushed,
  a pull request opened; `curl -X POST …/api/v1/repos/<owner>/<repo>/statuses/<sha>` with `pending`, `failure`, `success`: the merge opens only at success; a push
  to main over HTTP and over SSH is refused (`remote: MatGit: main takes changes only through a pull request.`).
- **Test account (always):** `admin@example.com` / `Start12345`, user name `demo` (`admin` is a reserved name) – the first account of a fresh stack (it becomes the administrator).
- **Real UI tests are end to end in a browser** (Playwright's own headless shell via `__launchTarget()`): every page, a phone (390 px), dark mode. The
  screenshots of `docs/images` come from such a run against generic demo data (never real data).
- **Migrations:** `dotnet ef migrations add <Name> -p src/MatGit -o Data/Migrations` (local tool in `dotnet-tools.json`; a design-time factory exists). Applied at start-up.
- **Look:** The look is `airy` (`data-look` on `<html>` in every layout, MatDesign rule COLOR-12).
- **Updating MatUi:** take the release of MatDesign (`origin/main`): the CSS is the parts of `src/MatUi/wwwroot/css` joined in the order of `ToolkitFiles.CssParts`
  with the header line of the bundle; `matui.js`, `matui.boot.js`, `matui-icons.svg` as they are. **MatPlatform:** `node tools/matplatform-copy.js ../MatGit/src/MatGit` in MatDesign.
- **Logo:** `node scripts/logo.js` writes the SVGs (mark, favicon, maskable, mono, logo, logo-dark), `scripts/icons.ps1` the PNGs with Playwright's headless shell. The glyph of
  the menu is `mat-i-matgit` in `wwwroot/img/app-icons.svg` (with the icons only MatGit has: repo, branch, commit, pull, merge, fork, issue …).
- Write files with the editor tools, not with shell heredocs that contain apostrophes or backslashes (Git Bash also rewrites arguments that start with `/`).

## Map

```
src/MatGit
  Program.cs                 composition root: services, cookie auth (+ MatIdentity), page routes (/owner/repo/src/**, /new/**, /pulls), git endpoints, /api/v1,
                             /internal/ssh, platform, the background services (MailService, WebhookQueue, SshServer); `--healthcheck` and `--ssh` answer
                             before the web host is built
  Infrastructure.cs          HealthCheck (--healthcheck), Database.MigrateWithRetry, SecurityHeaders (CSP), MaintenanceService (every 6 hours: Instance.CleanUpAsync)
  Data/                      Entities.cs (User, UserSession, Owner, OrganizationMember, Repository, Collaborator, Star, Issue, PullRequest, IssueComment, Label,
                             IssueLabel, AccessToken, SshKey, Webhook, WebhookDelivery, Activity, SystemSetting, CommitStatus, BranchRule, CheckSource), AppDbContext.cs, Migrations/
  Services/Git/              the machinery: GitCli (runs git: list arguments, an empty global config, no prompt, safe.directory), GitReader (refs, trees, blobs, log,
                             last commits of a folder in one walk, diffs, merge-base), GitWriter (init, commits through a temporary index, commit-tree, update-ref with
                             the old value, merge-tree, clone, import over http(s) only, fetch), DiffParser, GitNames (owner, repository, ref names, paths),
                             GitProtocol (smart HTTP), GitAuth (HTTP Basic: token or password, cached a minute), GitEndpoints (git, raw, archive, /live/suggest,
                             /live/people), RepositoryStore (where the repositories are, and the hooks of a push over HTTP), GitHooks (the pre-receive of the
                             branch rules), AccessTokens, ActivityLog; git over SSH: SshServer (starts and
                             watches sshd, host keys, sshd_config, helper.json, clone addresses), SshEndpoints (/internal/ssh/keys, serve, done: only the
                             helper), SshHelper (the verb `--ssh keys|serve` sshd runs)
  Services/Hooks/            Webhooks (THE business layer of the webhooks: manage, test, redeliver; fired by PushEvents, Issues, PullRequests; DeliverAsync signs and
                             posts one delivery; the hosts of the local network System lists), WebhookPayloads (push, issues, pull_request, issue_comment, status, ping), WebhookQueue (the background service: a queue
                             of delivery ids, 4 workers, a sweep every 2 minutes, DataProtection of the secrets, two HTTP clients: one that never connects to the
                             local network, checked per connection)
  Services/Api/              ApiEndpoints (/api/v1: who calls, the routes, paging with X-Total-Count and Link), ApiShapes (records of the business layer → the shapes
                             of Gitea, shared by the API and the payloads), ApiModels (the records of those shapes, snake_case)
  Services/                  THE business layer, static classes taking a GitContext (db, store, mail, public address, webhook queue, SSH address: null while
                             sshd does not run) and an Actor: Permissions (THE check),
                             Owners, Accounts, ExternalSignIn, AccountData (GDPR), Profiles, UserAdmin, SshKeys (parser, fingerprints, the keys of a person,
                             who signs in), Organizations (+ People), Repositories, Collaborators,
                             CodeBrowser, FileEditor, Issues, Labels, PullRequests, CommitStatuses (the checks CI systems report), CheckSources (the runners that own checks, tokens mgc_…), BranchRules (patterns, what
                             a push and a merge may), PushEvents (after every change of refs), Notifications (mails), IssueCounters,
                             Dashboard, Instance (settings, numbers, housekeeping); MarkdownRenderer, Highlighter, ActivityText (one sentence, or Short inside a block);
                             LanguageStats (languages by file names), RepoGlances (language, last commit, checks for lists; cached until the next push), FeedView (activity by day, person, repository); MenuService (the shell), Ui, Dates (+ Ago),
                             ListModels (toolbar, pager), ViewModels (the models of the partials)
  MatPlatform/               copy of the shared package (MatDesign, 2.4.0). Never edit here.
  Platform/                  MatGitPlatform (consumes, launcher, widgets, tiles, settings, the action cleanUp, health), MatGitIdentityUsers
  Controls/                  ONE code base per control: <mg-field>, <mg-buttons>, <mg-tabs>/<mg-tab> (no table: lists are rows, see UI)
  Pages/                     AppPageModel (+ RepoPageModel: the repository of the address, 404 without read access), Index, Overview, About, Error,
                             Explore (repositories, people, organizations), Profile (/{owner}), MyRepos (/Repositories, New), MyIssues (/Issues), Orgs (/Organizations,
                             Edit, Members), Repo (Code, Commits, Commit, Branches, Tags, Find, FileEdit, Issues (+ pulls), IssueNew, Issue, IssueEdit, CommentEdit,
                             Pull, Compare, Labels, LabelEdit, Settings, Collaborators, Rules, RuleEdit (branch rules), Sources, SourceEdit (check sources), Webhooks, WebhookEdit, WebhookDelivery, Fork;
                             partials _RepoHead, _CloneDialog, _EmptyRepo, _RefDialog, _CommitList, _Diff, _IssueTable, _IssueRow, _Timeline, _CommentForm, _IssueSide, _IssueTitle, _About, _SettingsTabs,
                             _DeliveryState, _StatusIcon, _Checks, _HowTo),
                             Account (Login, Register, profile, Password, Tokens, Keys (SSH), Data, Logout),
                             Admin (Users, Organizations, Repositories, Connections, Activity, System), Shared (_Layout, _Menu, _Toolbar, _Pager, _Empty, _Feed,
                             _RepoTable, _RepoFacts, _MemberTable, _Commands, _Wordmark …)
  wwwroot/                   css/app.css (mg-*: rows, hues, overview, repository head, code, diff, Markdown, timeline, merge box, checks), js (offline, pwa, repo, zone), sw.js (shell cache, the read pages
                             network-first with a copy; git, raw and archives never touched), manifest, robots.txt, llms.txt
tests/MatGit.Tests           unit + git + database + git-over-HTTP + git-over-SSH + webhook + API + checks tests
```

## Conventions

**Git**: everything a person typed is checked by `GitNames` before it reaches git, arguments are a list (never a shell), a revision always follows
`--end-of-options`. A ref is moved only with its old value as a condition (`update-ref <ref> <new> <old>`), so a change of the browser never overwrites a push.
Imports use `protocol.allow=never` with only http and https allowed, a password only as a header of that call, and (unless System allows it) no address of the
local network. Internal refs: `refs/pull/<n>/head` (heads of pull requests, not pushable: `receive.hideRefs`), `refs/matgit/*` (hidden from clients).
After every change of refs (a push, a commit of the browser, a merge, a deleted branch) `PushEvents.AfterChangeAsync` runs.

**Checks and branch rules**: a `CommitStatus` is one report of a check (`Context`) of a commit; every report is kept (at most 1000 per commit), the newest of a
context counts, the worst of those (error < failure < warning < pending < success, the order of `CommitState`) is the state of the commit (`CommitStatuses`). Who
may write reports (a read-only token never). A `CheckSource` (Settings → Checks) binds checks to a runner or an app: it owns names or patterns (`ci/*`, `CheckSources.Matches`), reports with a token of its own
(`mgc_…`, SHA-256 only, shown once; the API's filter lets it do nothing but `POST …/statuses/{sha}` of its repository, `CommitStatuses.CreateAsSourceAsync`), and
its reports carry `SourceId`. A check a source owns is refused to people (403, `Statuses.Context.Bound`), a source reports only what it owns; what counts
(`CheckSources.Counts`: an owned check only from one of its owners) decides the combined state, the states of the lists and so the gate of a merge, so a report a
person made before the binding, or one of a source deleted since, no longer counts. A check no source owns is reported by whoever may write (as before).
A `BranchRule` names branches by a pattern (`GitNames.IsRefName` with `*` for any text, nothing else special, never
`**`); rules that match a branch add up (`BranchRules.For`), and they bind everybody, administrators too. A push is checked by git itself: receive-pack runs with
`-c core.hooksPath=<folder of the app>` (`RepositoryStore.Hooks` for HTTP, `/data/ssh/hooks` for SSH; `GitHooks.Write` at every start) and the rules of the
repository in `MATGIT_RULES` (`BranchRules.HookRules`: a line per rule, its letters `f` no force push, `d` no deletion, `p` only through pull requests once the branch is there, and its
pattern), so the `pre-receive` (`GitHooks.PreReceive`, POSIX sh: `case` for the pattern, `git merge-base --is-ancestor` for a force push) needs no database and
no call back; a push that breaks a rule is refused as a whole before a ref moves. No rule: git runs without the hook. The SSH helper refuses a push with rules
when the hook is missing (closed, not open). A local push does not pass the client's `-c` on to receive-pack: a test runs it as the server does
(`--receive-pack="git -c core.hooksPath=… receive-pack"`). The browser asks `BranchRules.RefuseAsync` (`FileEditor`: a commit to a branch matching `p` that is there; making a `p` branch, by a push or in the browser, is allowed, as on GitHub;
`CodeBrowser.DeleteBranchAsync`: `d`); a merge asks `BranchRules.CheckAsync` at the head it merges (`PullRequests.MergeAsync`, shown by `Mergeability.Gate`).
A merge through MatGit moves a `p` branch (that is its purpose); a pull request merged on a machine cannot be pushed into a `p` branch.

**Git over SSH (OpenSSH, decided)**: the SSH server is OpenSSH's `sshd`, not a library in the app. The .NET SSH servers either lack Ed25519 (the default key of
`ssh-keygen` today; Microsoft.DevTunnels.Ssh), are unmaintained (FxSsh) or commercial, and SSH.NET is only a client; OpenSSH takes every key people have (Ed25519,
ECDSA, RSA with SHA-2, FIDO security keys), speaks the current key exchanges, is the most reviewed SSH server there is and gets its fixes with the image. It is
how Gitea's image does it. How it fits: `SshServer` (a hosted service) starts `sshd -D -e` as the app's own user (no root; port 7022; `PidFile none`) once
Kestrel listens, with host keys made once in `/data/ssh` and an `sshd_config` written at every start (only `publickey`, `AllowUsers git`, `DisableForwarding`,
`PermitTTY no`, `AcceptEnv GIT_PROTOCOL`), and restarts it when it ends. The image names the app's user a second time as `git` (same uid, no password), so
`git@host` signs in as the user sshd runs as. sshd knows no key: `AuthorizedKeysCommand` runs `dotnet MatGit.dll --ssh keys <dir> %t %k` (`SshHelper`, before the
web host is built), which asks `/internal/ssh/keys` and prints `restrict,command="… --ssh serve <dir> <key id>" <key>`. The forced command asks
`/internal/ssh/serve` (the key's person, `Repositories.FindAsync`, `RepoView.CanWrite` for `git-receive-pack`, a key that only reads never pushes; a push gets a
ticket), then runs git itself with the channel as its input and output (no pack passes through the app), and after a push calls `/internal/ssh/done`
(`PushEvents.AfterChangeAsync`, like git over HTTP). What a push changed comes from git itself: the helper's receive-pack runs with
`core.hooksPath=/data/ssh/hooks`, whose `post-receive` (`SshServer.PostReceive`, written at every start) writes `<old> <new> <ref>` into a file of this push, sent with
`/done` (`PushEvents.FromPostReceive`), so a change by somebody else while the session is open (a pre-push hook takes minutes) is never reported twice; only when
the hook did not run are the refs of `/serve` and of now compared. The helper's call has no address of a browser, so the links of its webhooks and mails take
`Instance.BackgroundBaseUrlAsync`: the public address, else `SystemSetting.SeenUrl` (the address an administrator last opened a page at, `RememberUrlAsync`;
never from anybody else, whose `Host` could be forged), else the loopback one. `/internal/ssh/*` answers only on a loopback local address with the secret of this
start (`/data/ssh/helper.json`, 0600, new at every start); else 404. The price: a helper process per check (~0.2 s; sshd asks twice per key) and the SSH test
runs only where sshd is. Development (`dotnet run`, the tests) has `Ssh:Enabled` false; `Ssh:Port`, `User`, `Helper`, `Daemon` are configuration for tests.
The port of the clone addresses is `SshServer.PublicPortAsync`: `Ssh:PublicPort` (env `Ssh__PublicPort`, passed by a broker such as MatOS that publishes 7022 at
another port of the host, and moves it when the port is taken), else System's `SshPort`, else `Ssh:Port`. While `Ssh:PublicPort` is set it wins like
`MAT_PUBLIC_URL`: `SshServer.FixedPublicPort` goes to `Instance.SettingsAsync`/`SaveSettingsAsync` (a change of the port is ignored, `SystemSettings.SshPortFixed`)
and to `MatGitPlatform.Describe` (the field `sshPort` is fixed); System shows the field read-only. It is bound as text: a value that is no port 1–65535 is
ignored with a warning at the start instead of stopping it; empty means not set.

**Database (PostgreSQL)**: tables PascalCase and singular, key always `Id` BIGINT, every record has `CreateDate/CreateUserId/UpdateDate/UpdateUserId` (filled by
`AppDbContext.SaveChanges`), `UpdateState` (0 deleted, 1 created, 2 updated) for soft delete (`User`, `Owner`, `Repository`, `Issue`, `IssueComment`): a deleted
owner or repository frees its name (filtered unique indexes). A `Token` (uuid) where a key is a security feature (`UserSession`, `AccessToken`).

**Security**: every page and every git call goes through `Permissions` (repository: owner and administrators Admin, organization members their level,
collaborators theirs, everybody Read on a public repository of a public owner; a read-only token never more than Read); what may not be seen answers 404 (git: 401
without credentials, so git asks for them). The business layer checks again what the page checked (`RepoView.CanWrite`, `CanAdmin`). Markdown has no HTML of
its author and only safe links; raw files are served with a sandboxing CSP and `nosniff`. Access tokens are kept as SHA-256 only and shown once. SSH keys are
public: kept as they are, a fingerprint belongs to one person (unique), a pasted private key is refused and not shown back.
A read-only token never changes anything: `Issues.CanOpen` and `Permissions.RepositoryOwnersAsync` refuse it, and the API refuses every change with it (403).

**Webhooks**: a change of the business layer fires them after it is saved (`Webhooks.PushAsync`, `IssueAsync`, `CommentAsync`, `StatusAsync`); firing never throws into the
caller (a failure is logged by the queue). One `WebhookDelivery` per webhook is written first, then its id is queued (`GitContext.Hooks`; null in tests that do not
deliver: the row waits). The queue claims a delivery (Pending → Sending) before it posts it, so it never goes out twice; what was Sending at a start failed
("interrupted"), what waits more than a day failed ("expired"); deliveries are deleted after 30 days. Payloads are made for nobody in particular (no address of a
person, `Actor.Anonymous` as the viewer). Headers: `X-MatGit-*` plus the same under GitHub's and Gitea's names; the signature is the hex HMAC-SHA256 of the body.
The secret is protected with DataProtection (`WebhookQueue.Protect`), never shown again; the address goes to the log without its query. A webhook never posts to
the local network unless System → `ImportFromLocalNetwork` allows it (the same switch as imports) or System lists its host (`WebhookHosts`, by the name the address
writes, not what it resolves to: a CI next to MatGit without opening the whole network): checked on save and on every connection (`ConnectCallback`); no
redirects, no proxy, 10 seconds.

**API (`/api/v1`)**: the paths, parameters and JSON of the Gitea API (1.22; `/version` answers `1.22.0+matgit-<version>`), snake_case (`ApiShapes.Json`). Who
calls: `token mgt_…`, `Bearer mgt_…`, HTTP Basic (as git), or the signed-in browser for GET only (a change needs a token: no CSRF). Every endpoint goes through
the business layer (a `RepoView` of `Repositories.FindAsync` is the proof of read access): not readable 404, readable but not allowed 403, invalid 422 with the
messages of the business layer. A handler that takes only `HttpContext` is wrapped with `Typed(...)` (else ASP.NET takes it for a `RequestDelegate` and drops
its answer). `/api` itself (without `v1`) belongs to MatPlatform.

**UI (MatDesign rules)**: CRUD = list page (toolbar above, rows, pager under it, actions left below) + separate edit page (Save, Back, other buttons, space,
Delete; FORM-09: no danger zone). A repository has **tabs** (Code, Issues, Pull requests, Commits, Branches, Tags, Settings), its settings (General,
Collaborators, Branches (the branch rules), Checks (the check sources), Webhooks: the edit page of a webhook is Save, Back, Test, space, Delete, with its recent deliveries under it), a pull request (Conversation,
Commits, Files changed). `_RepoHead` is the one compact head of all its pages: tile, owner / name (the only h1), state, and Star, Fork, Clone (a dialog with
HTTPS, SSH and the archives); the description only on the code; on a phone Star, Fork and Clone only on the tab Code.
**Lists are rows, never tables:** `ul.mat-itemlist.mat-itemlist--inset.mg-rows` > `li.mg-row` with `mg-row__lead` (tile, avatar, state), `mg-row__main` (`mg-row__title` with
`a.mg-row__link`, whose area is the whole row; `mg-row__text`; `mg-row__meta`) and `mg-row__end`; on a phone the same row (`mg-row--wrap` puts the end below, `mg-row__hide`
leaves a detail out). What the rows need is read together in the page model (`RepoTableAsync`,
`CommitStatuses.StatesAsync` for many repositories), never per row or in a partial. People are `Ui.Avatar(name)`, repositories `Ui.RepoTile(…)`: one of eight hues by the name, the only literal colours of `app.css`.
The README and comments are Markdown with headings one level lower (one h1 per page) and `align` instead of inline styles (the CSP forbids them). A form that posts with an `action` carries `asp-antiforgery="true"`. The version at the foot of the menu links to `/About`.
The code view, the diff and Markdown are the special UI of the app (`mg-code`, `mg-diff`, `mg-markdown`), coloured only with tokens of the toolkit.

**Code**: Microsoft C# guidelines, file-scoped namespaces, `.editorconfig`. The business layer is static classes taking the context and the actor; no database
queries in page models or views beyond calling the business layer. English identifiers and comments, UI texts only in the catalog. A folder of `Pages` must not be
called like a class of `Services` (it would hide it): hence `MyRepos`, `MyIssues`, `Orgs`, `Profile`.

**Compose files**: no environment variables to set, no placeholders; a stack (`name:`) per file; `docker-compose.yml` (release), `.dev.yml` (nightly + pgAdmin),
`.local.yml` (build + pgAdmin, subnet 10.253.84.0/24).

**Git (the repository)**: commit under the user's name; never add a Claude/Anthropic co-author trailer or a "generated with" line (global rule of the user; it
overrides any default). Branches: `main` = release, `dev` = development. Versions: release `<major>.<minor>.<build>-<date>`, development `nightly-<build>-<date>`,
local `local-<date>` (`Directory.Build.props`; `.github/workflows/build.yml` builds, tests and pushes the image `ghcr.io/real-ttx/matgit`).
