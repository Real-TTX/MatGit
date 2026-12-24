<p align="center"><img src="docs/logo/matgit-logo.svg" alt="MatGit" width="240"></p>

# MatGit

A **Git server of your own** with a web interface – an alternative to Gitea, built like every app of the Mat family:

- **Repositories** of people and organizations: clone and push over HTTPS (the smart HTTP protocol of git, versions 0, 1 and 2) or **SSH** (OpenSSH, port 7022,
  with the keys of the people), public and private ones,
  empty, with a first README and `.gitignore`, or **imported** from GitHub, GitLab, Gitea or any https address. Forks, stars, archived repositories.
- An **overview** of what waits for you (assigned to you, pull requests to review, failed checks), your last repositories with language, last commit and checks, and
  what happened, by day.
- **Code** in the browser: folders with the last commit of each entry and the README, files with line numbers and highlighting, Markdown rendered, pictures,
  the history of a ref or a path, commits with their diff, branches (ahead / behind the default branch), tags, archives (ZIP, tar.gz), *Go to file*.
  Files are **edited, created, renamed and deleted in the browser**, on a branch or on a new branch for a pull request.
- **Issues** with labels, an assignee and a conversation in Markdown; **pull requests** from a branch or a fork, with their commits and files, checked for
  conflicts without a work tree, merged as a merge commit, squashed or fast-forwarded. A pull request merged on a machine and pushed is recognised as merged.
- **People**: organizations whose members read, write or administer all their repositories, collaborators per repository, **access tokens** for git over HTTPS
  and the API (read only, or read and write; with an end date), **SSH keys** for git over SSH (Ed25519, ECDSA, RSA, security keys; read only, or read and write),
  sign-in through **MatIdentity**, mails about issues and pull requests through **MatSMTP**.
- **Webhooks** per repository for CI systems and other services: pushes, issues, pull requests, comments and checks as JSON in the shapes of Gitea (close to
  GitHub), signed with HMAC-SHA256, delivered in the background, every delivery kept 30 days with its request and answer, a test and *Send again*.
- **Checks and branch rules**: CI systems report the state of a commit (the commit status API of Gitea and GitHub); MatGit shows it at the commits, the branches
  and the pull requests. A **branch rule** forbids force pushes and deleting a branch, lets it change only through pull requests and holds a merge until the
  checks it requires pass, for git over HTTP and SSH, the browser and merges alike.
- A **REST API** under `/api/v1`, modelled on the Gitea API, so tools such as `tea` work: the person, repositories, branches, labels, issues with comments,
  pull requests, the statuses of commits; authenticated with the same access tokens.

Part of the Mat family: the look is [MatDesign](https://github.com/Real-TTX/MatDesign)'s MatUi (0.20.0), the platform contract is MatPlatform 2.4 (contract 2).
English and German, a PWA (installable, the pages seen last stay readable offline).

<p align="center"><img src="docs/images/repository.png" alt="A repository: its branch, the files with their last commits, the README and the languages" width="900"></p>

## Screenshots

| | |
|---|---|
| ![Overview](docs/images/overview.png) The overview: what waits for you, your repositories, what happened | ![A file](docs/images/file.png) A file with line numbers and highlighting |
| ![Commits](docs/images/commits.png) The history of a branch | ![A commit](docs/images/commit.png) A commit with its diff |
| ![Issues](docs/images/issues.png) Issues with search, filters, labels, comments and assignees | ![An issue](docs/images/issue.png) The conversation of an issue |
| ![A pull request](docs/images/pull.png) A pull request with its checks, ready to merge | ![Files changed](docs/images/pull-files.png) The files a pull request changes, as a list and as a diff |
| ![Compare](docs/images/compare.png) Comparing two branches before opening a pull request | ![Branches](docs/images/branches.png) Branches, ahead and behind |
| ![New repository](docs/images/new-repository.png) A new repository, or an import | ![Explore](docs/images/explore.png) Everything you may read |
| ![An organization](docs/images/organization.png) An organization and its repositories | ![Settings](docs/images/settings.png) The settings of a repository |
| ![Tokens](docs/images/tokens.png) Access tokens for git | ![System](docs/images/system.png) The settings and numbers of the installation |
| ![Dark](docs/images/overview-dark.png) Dark mode | ![A diff in the dark](docs/images/pull-files-dark.png) A diff in the dark mode |
| ![A file in the dark](docs/images/file-dark.png) A file in the dark mode | ![Connections](docs/images/connections.png) The Connections area of the platform |

<p align="center">
  <img src="docs/images/phone-overview.png" alt="The overview on a phone" width="240">
  <img src="docs/images/phone-repository.png" alt="A repository on a phone" width="240">
  <img src="docs/images/phone-file.png" alt="A file on a phone" width="240">
  <img src="docs/images/phone-issue.png" alt="An issue on a phone" width="240">
  <img src="docs/images/phone-menu.png" alt="The menu on a phone" width="240">
</p>

## Start

```bash
docker compose up -d          # docker-compose.yml: MatGit and PostgreSQL, port 7084 (web, git over HTTP) and 7022 (git over SSH)
```

Open <http://localhost:7084>: the first account that registers is the administrator (its user name is the first part of the addresses of its repositories).
Then **New repository**, or push an existing project:

```bash
git remote add origin http://localhost:7084/<user>/<repository>.git
git push -u origin main
```

Git asks for a user name and a password: your **user name** and an **access token** (Settings → Access tokens; a local account may also use its password,
people who sign in through MatIdentity need a token). On another host put MatGit behind a TLS proxy (Matcad, Caddy, Traefik …) and set its public address
(Administration → System, or `MAT_PUBLIC_URL`): the clone addresses and the links in mails use it.

### Git over SSH

Add the public key of your machine under **Settings → SSH keys** (`cat ~/.ssh/id_ed25519.pub`; no key yet: `ssh-keygen -t ed25519`), then:

```bash
ssh -T -p 7022 git@localhost                                   # "Hi <user>! …": the key works (there is no shell)
git clone ssh://git@localhost:7022/<user>/<repository>.git
```

The SSH server is OpenSSH's `sshd`, started by MatGit itself in the container: as the app's own user (no root), on port 7022, with its own host keys in the
volume (`/data/ssh`, made at the first start; their fingerprints are on the page SSH keys). Only keys sign in, no password; the user is always `git`, the key says
who it is. A key that only reads clones and pulls. When people reach SSH at another port (22 behind a router, `"22:7022"` in the compose file), set it on
Administration → System → Repositories: the clone addresses show it (`git@host:owner/repo.git` on port 22). A broker that publishes the port itself passes it as
`Ssh__PublicPort` (MatOS does, also when it moves SSH to another free port): then the addresses follow it and the field on System is fixed.

### Addresses

| Address | What |
|---|---|
| `/{owner}` | a person or an organization with its repositories (`?tab=members`) |
| `/{owner}/{repo}` | the code of the default branch; `/src/{ref}/{path}` a folder or a file at a branch, a tag or a commit |
| `/{owner}/{repo}.git` | git: `info/refs`, `git-upload-pack` (clone, fetch), `git-receive-pack` (push) |
| `ssh://git@{host}:7022/{owner}/{repo}.git` | git over SSH (the same two services) |
| `/{owner}/{repo}/raw/{ref}/{path}`, `/archive/{ref}.zip` | a file as it is, an archive |
| `/{owner}/{repo}/commits/{ref}`, `/commit/{id}`, `/branches`, `/tags` | history, a commit, branches, tags |
| `/{owner}/{repo}/issues`, `/pulls`, `/labels`, `/compare` | issues, pull requests, labels, a new pull request |
| `/{owner}/{repo}/settings/branches` | the branch rules of a repository |
| `/{owner}/{repo}/settings/hooks` | the webhooks of a repository, their recent deliveries |
| `/api/v1` | the REST API (the shapes of Gitea; see below) |
| `/api` | the Mat platform contract (description, health, state, settings, actions, connections) |

Who may do what: everybody reads a public repository of a public owner (unless the installation asks everybody to sign in); a private one only the people with
access. **Read** clones and opens issues, **Write** also pushes, merges and manages issues, **Admin** also changes the settings, the collaborators and deletes. The
owner of a repository and the administrators of the installation may everything; a token or a key that only reads never pushes; an archived repository is
read only.

## Webhooks

A repository's administrators add webhooks under **Settings → Webhooks**: an http or https address, an optional secret and the events.

| Event | When |
|---|---|
| `push` | branches and tags pushed, created or deleted, also a merge or a commit in the browser (one delivery per ref, up to 20 commits with their files) |
| `issues` | an issue opened, edited, closed, reopened, assigned, unassigned, its labels changed |
| `pull_request` | a pull request opened, edited, closed, reopened, merged (`closed` with `"merged": true`), new commits on its head (`synchronized`) |
| `issue_comment` | a comment of an issue or a pull request created, edited or deleted (`is_pull` tells which) |
| `status` | a CI system reported the state of a check of a commit |

MatGit posts JSON in the shapes of Gitea (which follow GitHub), so receivers written for either understand it. The event is in `X-MatGit-Event` (also
`X-GitHub-Event` and `X-Gitea-Event`), the id of the delivery in `X-MatGit-Delivery`. With a secret every delivery is signed: `X-MatGit-Signature-256` is
`sha256=` and the hex HMAC-SHA256 of the body with the secret (the same as `X-Hub-Signature-256`; `X-Gitea-Signature` without the prefix):

```js
const expected = 'sha256=' + crypto.createHmac('sha256', secret).update(rawBody).digest('hex');
const valid = crypto.timingSafeEqual(Buffer.from(expected), Buffer.from(request.headers['x-matgit-signature-256'] ?? ''));
```

Deliveries go out in the background (a receiver has 10 seconds to answer; redirects are not followed) and are kept 30 days, each with its request and the
answer. **Test** sends the last commit of the default branch as a push (a `ping` for an empty repository); **Send again** repeats a delivery. A webhook never
posts to an address of the local network (loopback, private ranges, link-local) unless Administration → System allows it, so nobody makes MatGit call the
services next to it; this is checked when the webhook is saved and again at every connection. To reach one CI next to MatGit without opening the whole local
network, list its host there (*Webhooks to these hosts of the local network*: `jenkins`, `ci.home.lan`, `10.0.0.5`).

## Checks and branch rules

A CI system reports what it found for a commit with an access token that may write, through the commit status API of Gitea and GitHub:

```bash
curl -X POST -H "Authorization: token mgt_…" -H "Content-Type: application/json"   -d '{"state":"success","context":"ci/build","target_url":"https://ci.example.com/runs/42","description":"All tests passed"}'   https://git.example.com/api/v1/repos/<owner>/<repo>/statuses/<commit>
```

A state is `pending`, `success`, `failure`, `error` or `warning`; every report is kept, the newest one of each `context` counts, and the worst of those is
the state of the commit. It shows as an icon in the history and on the branches, with the list of checks on the commit and on the pull request.

A repository's administrators add **branch rules** under **Settings → Branches**: for a branch or a pattern (`release/*`, `*` is any text) no force push, no
deletion, changes only through pull requests, and the checks that must be a `success` at the head of a pull request before it is merged. Several rules for one
branch add up; they hold for everybody, administrators too (they change the rule instead). git over HTTP and SSH enforce them in a `pre-receive` hook of MatGit,
so a push that breaks one is refused as a whole (`remote: MatGit: main takes changes only through a pull request.`); the browser and the merge button ask the
same rules.

**Check sources** bind a check to the runner that reports it, so nobody with write access can set a required check to green by hand. Under **Settings →
Checks** the administrators register a source (a CI runner or an app) with the names of the checks it owns (`ci/build`, or `ci/*`); it gets a token of its own,
`mgc_…`, shown once. From then on only that source reports those checks (a person gets 403), the token does nothing else (no other call, no other repository),
and a branch rule counts only the reports of the source (older reports of people no longer count; deleting the source takes its reports out of the count too). A
check no source owns is reported by whoever may write, as before.

```bash
curl -X POST -H "Authorization: token mgc_…" -H "Content-Type: application/json"   -d '{"state":"success","context":"ci/build"}'   https://git.example.com/api/v1/repos/<owner>/<repo>/statuses/<commit>
```

## REST API

`/api/v1` follows the Gitea API (paths, parameters, JSON in snake_case, `X-Total-Count` and `Link` on lists, `page` and `limit` up to 50), so `tea` and the
Gitea SDKs work:

```bash
tea login add --name matgit --url https://git.example.com --token mgt_…
curl -H "Authorization: token mgt_…" https://git.example.com/api/v1/user
```

Authenticate with an access token (`Authorization: token mgt_…` or `Bearer mgt_…`) or HTTP Basic as for git. Without credentials the API answers what a
visitor may read; a browser that is signed in may read too, but a change always needs a token. A token that only reads changes nothing (403); what the caller
may not see is 404.

| Endpoint | What |
|---|---|
| `GET /version` | the Gitea API version it follows (`1.22.0+matgit-…`) |
| `GET /user`, `GET /users/{name}` | the caller, a person or an organization (the address only for the person themselves and administrators) |
| `GET /user/repos`, `GET /users/{name}/repos`, `GET /orgs/{org}/repos`, `GET /repos/search` | repositories (`q`, `uid`, `mode`, `private`, `archived`, `sort`, `order`) |
| `POST /user/repos`, `POST /orgs/{org}/repos` | a new repository (`name`, `description`, `private`, `auto_init`, `gitignores`, `default_branch`) |
| `GET`, `DELETE /repos/{owner}/{repo}` | a repository; delete it (its administrators) |
| `GET /repos/{owner}/{repo}/branches`, `…/branches/{branch}`, `…/labels` | branches with their last commit and what their rules require (`protected`, `status_check_contexts`), labels |
| `POST`, `GET /repos/{owner}/{repo}/statuses/{sha}` | report the state of a check of a commit (people who may write, or the check source that owns it with `mgc_…`); its reports, newest first (`state`) |
| `GET /repos/{owner}/{repo}/commits/{ref}/statuses`, `…/commits/{ref}/status` | the reports of a commit, branch or tag; the newest of each check together with their worst state |
| `GET`, `POST /repos/{owner}/{repo}/issues` | issues and pull requests (`state`, `type=issues\|pulls`, `q`, `labels`); open an issue |
| `GET`, `PATCH /repos/{owner}/{repo}/issues/{index}` | one; change its title, text or `state` (`open`, `closed`) |
| `GET`, `POST /repos/{owner}/{repo}/issues/{index}/comments` | its comments; add one |
| `GET /repos/{owner}/{repo}/pulls`, `…/pulls/{index}` | pull requests with their branches, commits and whether they merge cleanly |

## Settings

No variable is required. All of these are optional and set by Mattiverse when it installs MatGit; without it they go under `environment:` of `web`.

| Variable | Meaning |
|---|---|
| `MAT_PUBLIC_URL` | the public address (clone addresses, links in mails); while set, it is fixed on Administration → System |
| `Ssh__PublicPort` | the port of git over SSH in the clone addresses (1–65535: the port of the host that 7022 is published at); while set, it is fixed on Administration → System |
| `MAT_API_KEY` | the key of the platform API (`/api`) for a broker |
| `MAT_FRAME_ANCESTORS` | the origins that may show MatGit in a frame (Mattiverse) |
| `MATIDENTITY_AUTHORITY`, `_INTERNAL_URL`, `_CLIENT_ID`, `_CLIENT_SECRET` | sign-in through MatIdentity |
| `MATSMTP_HOST`, `_PORT`, `_USERNAME`, `_PASSWORD`, `_FROM`, `_TLS` | mail through MatSMTP |

Administration → System: open sign-up, *visible only after sign-in*, whether people create organizations, the public address, the default branch of new
repositories, imports and webhooks in the local network (off by default, so nobody makes MatGit read or call the services next to it), the hosts of the local
network webhooks may reach anyway (a CI next to MatGit), the SSH port of the clone addresses, the housekeeping (`git gc --auto`, sizes, deliveries of webhooks older than 30 days).

## Development

- `./scripts/redeploy.ps1` (or `.sh`) rebuilds the image and starts `docker-compose.local.yml`: the app on <http://localhost:7084>, pgAdmin on <http://localhost:7085>,
  PostgreSQL on `localhost:7086`. `-Clean` starts with empty volumes.
- `dotnet build MatGit.slnx`, `dotnet test`: the git tests run everywhere (they need `git` 2.38 or later); the database, repository, webhook, API and
  git-over-HTTP tests run with `MATGIT_TEST_DB`, an administrator connection string of a PostgreSQL; the git-over-SSH test also needs OpenSSH's server
  (`/usr/sbin/sshd`, Linux, not as root). `dotnet run` (Development) starts no SSH server (`Ssh:Enabled`).
- Compose files: `docker-compose.yml` (release, `:latest`), `docker-compose.dev.yml` (nightly, with pgAdmin), `docker-compose.local.yml` (built here, with pgAdmin).
- Versions: release `<major>.<minor>.<build>-<date>` (branch `main`), nightly `nightly-<build>-<date>` (branch `dev`), local `local-<date>`; the GitHub action builds,
  tests and pushes `ghcr.io/real-ttx/matgit` for both branches (amd64 and arm64).
- The logo in its levels of detail (mark, favicon, maskable, mono, word mark light and dark): `node scripts/logo.js` (SVGs), `./scripts/icons.ps1` (PNGs with Edge).

Made by Matthias Schmoldt.
