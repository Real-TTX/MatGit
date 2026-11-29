<p align="center"><img src="docs/logo/matgit-logo.svg" alt="MatGit" width="240"></p>

# MatGit

A **Git server of your own** with a web interface – an alternative to Gitea, built like every app of the Mat family:

- **Repositories** of people and organizations: clone and push over HTTPS (the smart HTTP protocol of git, versions 0, 1 and 2), public and private ones,
  empty, with a first README and `.gitignore`, or **imported** from GitHub, GitLab, Gitea or any https address. Forks, stars, archived repositories.
- **Code** in the browser: folders with the last commit of each entry and the README, files with line numbers and highlighting, Markdown rendered, pictures,
  the history of a ref or a path, commits with their diff, branches (ahead / behind the default branch), tags, archives (ZIP, tar.gz), *Go to file*.
  Files are **edited, created, renamed and deleted in the browser**, on a branch or on a new branch for a pull request.
- **Issues** with labels, an assignee and a conversation in Markdown; **pull requests** from a branch or a fork, with their commits and files, checked for
  conflicts without a work tree, merged as a merge commit, squashed or fast-forwarded. A pull request merged on a machine and pushed is recognised as merged.
- **People**: organizations whose members read, write or administer all their repositories, collaborators per repository, **access tokens** for git (read only,
  or read and write; with an end date), sign-in through **MatIdentity**, mails about issues and pull requests through **MatSMTP**.

Part of the Mat family: the look is [MatDesign](https://github.com/Real-TTX/MatDesign)'s MatUi (0.12.0), the platform contract is MatPlatform 2.4 (contract 2).
English and German, a PWA (installable, the pages seen last stay readable offline).

<p align="center"><img src="docs/images/repository.png" alt="A repository: its branch, the files with their last commits, the README and the clone address" width="900"></p>

## Screenshots

| | |
|---|---|
| ![Overview](docs/images/overview.png) The overview: your repositories and what happened | ![A file](docs/images/file.png) A file with line numbers and highlighting |
| ![Commits](docs/images/commits.png) The history of a branch | ![A commit](docs/images/commit.png) A commit with its diff |
| ![Issues](docs/images/issues.png) Issues with search, filters, labels and assignees | ![An issue](docs/images/issue.png) The conversation of an issue |
| ![A pull request](docs/images/pull.png) A pull request, ready to merge | ![Files changed](docs/images/pull-files.png) The files a pull request changes |
| ![Compare](docs/images/compare.png) Comparing two branches before opening a pull request | ![Branches](docs/images/branches.png) Branches, ahead and behind |
| ![New repository](docs/images/new-repository.png) A new repository, or an import | ![Explore](docs/images/explore.png) Everything you may read |
| ![An organization](docs/images/organization.png) An organization and its repositories | ![Settings](docs/images/settings.png) The settings of a repository |
| ![Tokens](docs/images/tokens.png) Access tokens for git | ![System](docs/images/system.png) The settings and numbers of the installation |
| ![Dark](docs/images/file-dark.png) Dark mode | ![Connections](docs/images/connections.png) The Connections area of the platform |

<p align="center">
  <img src="docs/images/phone-repository.png" alt="A repository on a phone" width="240">
  <img src="docs/images/phone-file.png" alt="A file on a phone" width="240">
  <img src="docs/images/phone-menu.png" alt="The menu on a phone" width="240">
</p>

## Start

```bash
docker compose up -d          # docker-compose.yml: MatGit and PostgreSQL, port 7084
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

### Addresses

| Address | What |
|---|---|
| `/{owner}` | a person or an organization with its repositories (`?tab=members`) |
| `/{owner}/{repo}` | the code of the default branch; `/src/{ref}/{path}` a folder or a file at a branch, a tag or a commit |
| `/{owner}/{repo}.git` | git: `info/refs`, `git-upload-pack` (clone, fetch), `git-receive-pack` (push) |
| `/{owner}/{repo}/raw/{ref}/{path}`, `/archive/{ref}.zip` | a file as it is, an archive |
| `/{owner}/{repo}/commits/{ref}`, `/commit/{id}`, `/branches`, `/tags` | history, a commit, branches, tags |
| `/{owner}/{repo}/issues`, `/pulls`, `/labels`, `/compare` | issues, pull requests, labels, a new pull request |
| `/api` | the Mat platform contract (description, health, state, settings, actions, connections) |

Who may do what: everybody reads a public repository of a public owner (unless the installation asks everybody to sign in); a private one only the people with
access. **Read** clones and opens issues, **Write** also pushes, merges and manages issues, **Admin** also changes the settings, the collaborators and deletes. The
owner of a repository and the administrators of the installation may everything; a token that only reads never pushes; an archived repository is read only.

## Settings

No variable is required. All of these are optional and set by Mattiverse when it installs MatGit; without it they go under `environment:` of `web`.

| Variable | Meaning |
|---|---|
| `MAT_PUBLIC_URL` | the public address (clone addresses, links in mails); while set, it is fixed on Administration → System |
| `MAT_API_KEY` | the key of the platform API (`/api`) for a broker |
| `MAT_FRAME_ANCESTORS` | the origins that may show MatGit in a frame (Mattiverse) |
| `MATIDENTITY_AUTHORITY`, `_INTERNAL_URL`, `_CLIENT_ID`, `_CLIENT_SECRET` | sign-in through MatIdentity |
| `MATSMTP_HOST`, `_PORT`, `_USERNAME`, `_PASSWORD`, `_FROM`, `_TLS` | mail through MatSMTP |

Administration → System: open sign-up, *visible only after sign-in*, whether people create organizations, the public address, the default branch of new
repositories, imports from the local network (off by default, so nobody makes MatGit read the services next to it), the housekeeping (`git gc --auto`, sizes).

## Development

- `./scripts/redeploy.ps1` (or `.sh`) rebuilds the image and starts `docker-compose.local.yml`: the app on <http://localhost:7084>, pgAdmin on <http://localhost:7085>,
  PostgreSQL on `localhost:7086`. `-Clean` starts with empty volumes.
- `dotnet build MatGit.slnx`, `dotnet test`: the git tests run everywhere (they need `git` 2.38 or later); the database, repository and git-over-HTTP tests run with
  `MATGIT_TEST_DB`, an administrator connection string of a PostgreSQL.
- Compose files: `docker-compose.yml` (release, `:latest`), `docker-compose.dev.yml` (nightly, with pgAdmin), `docker-compose.local.yml` (built here, with pgAdmin).
- Versions: release `<major>.<minor>.<build>-<date>` (branch `main`), nightly `nightly-<build>-<date>` (branch `dev`), local `local-<date>`; the GitHub action builds,
  tests and pushes `ghcr.io/real-ttx/matgit` for both branches (amd64 and arm64).
- The logo in its levels of detail (mark, favicon, maskable, mono, word mark light and dark): `node scripts/logo.js` (SVGs), `./scripts/icons.ps1` (PNGs with Edge).

Made by Matthias Schmoldt.
