namespace MatGit.Services.Git;

/// <summary>
/// The hooks MatGit gives git when it receives a push (never those of a repository: <c>core.hooksPath</c> names a folder of the app). <see cref="PreReceive"/> enforces
/// the branch rules (<see cref="BranchRules"/>) for git over HTTP (<see cref="RepositoryStore.Hooks"/>) and over SSH (the folder of SSH, beside its
/// <c>post-receive</c>): the app hands it the rules of the repository in <see cref="RulesVariable"/>, so the hook needs no database and no call back. git runs it after
/// the objects arrived and before any ref moves; when it refuses, the whole push is refused and the client shows its messages (<c>remote: …</c>).
/// </summary>
public static class GitHooks
{
    /// <summary>The variable with the rules: a line per rule, its letters (<c>f</c> no force push, <c>d</c> no deletion, <c>p</c> only through a pull request) and its pattern.</summary>
    public const string RulesVariable = "MATGIT_RULES";

    /// <summary>
    /// git's <c>pre-receive</c>: for every branch the push changes, every rule whose pattern matches (<c>case</c>: <c>*</c> is any text; a pattern has nothing else that is
    /// special, <see cref="BranchRules.IsPattern"/>) refuses a deletion (<c>d</c>), a change of a branch that is there (<c>p</c>: making it is allowed) or a change whose old
    /// commit is not part of the new one (<c>f</c>, <c>git merge-base --is-ancestor</c>, which sees the objects of the push). Tags are not touched. All messages first, then the answer.
    /// </summary>
    public const string PreReceive = """
        #!/bin/sh
        # MatGit: the branch rules of the repository (Settings > Branches), checked for every branch a push changes. Written by MatGit at every start.
        [ -n "$MATGIT_RULES" ] || exec cat > /dev/null
        refused=0
        while read -r old new ref; do
          case "$ref" in refs/heads/*) ;; *) continue ;; esac
          branch=${ref#refs/heads/}
          case "$old" in *[!0]*) created=0 ;; *) created=1 ;; esac
          case "$new" in *[!0]*) deleted=0 ;; *) deleted=1 ;; esac
          while read -r flags pattern; do
            [ -n "$pattern" ] || continue
            case "$branch" in $pattern) ;; *) continue ;; esac
            case "$flags" in *d*) if [ "$deleted" = 1 ]; then echo "MatGit: $branch is protected: it may not be deleted." >&2; refused=1; fi ;; esac
            case "$flags" in *p*) if [ "$created" = 0 ] && [ "$deleted" = 0 ]; then echo "MatGit: $branch takes changes only through a pull request." >&2; refused=1; fi ;; esac
            case "$flags" in *f*) if [ "$created" = 0 ] && [ "$deleted" = 0 ] && ! git merge-base --is-ancestor "$old" "$new"; then echo "MatGit: $branch is protected: a force push is not allowed." >&2; refused=1; fi ;; esac
          done <<EOF
        $MATGIT_RULES
        EOF
        done
        exit $refused

        """;

    /// <summary>Writes <see cref="PreReceive"/> into a folder of hooks (made when missing), readable and runnable only by the app's user.</summary>
    public static void Write(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var path = Path.Combine(folder, "pre-receive");
        var temp = path + ".new";
        File.WriteAllText(temp, PreReceive.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The arguments that run a service of git with the hooks of <paramref name="folder"/> (before the name of the service).</summary>
    public static IEnumerable<string> HooksPath(string folder) => ["-c", "core.hooksPath=" + folder];
}
