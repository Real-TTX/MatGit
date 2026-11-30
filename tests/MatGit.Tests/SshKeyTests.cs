using System.Buffers.Binary;
using System.Text;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatGit.Tests;

/// <summary>
/// SSH keys: the parser (the formats of OpenSSH and RFC 4716, the fingerprints as <c>ssh-keygen -l</c> shows them, what it refuses), the commands git sends over
/// SSH, the addresses, the port a broker sets for them (<c>Ssh:PublicPort</c>) and the configuration of sshd; with a database the keys of the people (add, the same
/// key twice, rename, delete, who signs in) and the port of the configuration over the one of System.
/// </summary>
public sealed class SshKeyTests
{
    // made with ssh-keygen 10.3; the fingerprints are those of ssh-keygen -lf
    private const string Ed25519 = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIByung8t0uMx5bDKJbfdeQtP+FPKtx2SvFjFOM8uT3me ada@engine";
    private const string Ed25519Fingerprint = "SHA256:VH9gx/S7dokHGNmLN5G/xxRi2HrI8WMVAfYco+XagJ8";

    private const string Ecdsa256 = "ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBOR1xzOl1Khiwj6F1vTIGImoO1QNSW+BEAnsKcVBy69bopIYO34l6vkXogM9wp/qxfdTwtmpEmBWjgyjOLIvAqM= ec256";

    private const string Ecdsa521 = "ecdsa-sha2-nistp521 AAAAE2VjZHNhLXNoYTItbmlzdHA1MjEAAAAIbmlzdHA1MjEAAACFBAGhBxlBYaQ1Dh52ynt/Ax7lxLC5614xSSuDjuD+1mFCnOOMxO1gm1hxiuHwgYkt7iEt4SqOviGHhq3CyitP8j2yIQH7kDNvFDx8Lxk5ZlzCW8eVOuNhhInZ3PpW+foE6WSO6iSNvZ94v2t0H9nqcczYbC0S4+dQsySTuQYtqVnT1HiaaA== ec521";

    private const string Rsa2048 = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQCyqXdnHeqM88dJ0su83lVl3kJxan4AnYYDdW2H/0Dm1mvscSGYwSO9bRjK7naj5A2xySh6rNpHoJ7oB2EUrqIqBkcwumV/33QI6Fisv8ktQHV3w1OJu/7MoeuilBejDr+QLCw4QhmNt1A6vlc18mgBemTKtba4RNX4TctfMl7SLTk76Rop4irZ8yYbKCOJpjIxoBMKH8Ovs0pZEFiywX7qU43AYnEaIVOMEa9/tMt7TkaJq58Cv6r9Z5KWEF31qtlCX91iRGvU95s7b9njp2WHy8/QK39t2V9Zbl7lWmXWttZ2xt2MUhqoRUSeWIAK4oqfffEj+5hgYDU4eduK4ttd rsa2048";

    private const string Rsa1024 = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAAAgQDCc9Pn1P55neR3MA5yvIYihL/MDGw01l9V7QAf8Bx/eKuGJoWVQ0hRiU66C4cnrQuGLwx0ZSA4s2fETfxxDNEe0VK1YhYEprZjhxV5M1OYUyPQ3IGQycMKfaOq97+A0iio0TkNVQUT8KkmxjWkIqPEDvhrWc/Wr6MTc+npjuRC5Q== rsa1024";

    [Theory]
    [InlineData(Ed25519, "ssh-ed25519", "ED25519", 256, Ed25519Fingerprint, "ada@engine")]
    [InlineData(Ecdsa256, "ecdsa-sha2-nistp256", "ECDSA", 256, "SHA256:iR9njwQkET4SBPz6Jr3O33/6NFIcRAlZ7POqkr6Ikzc", "ec256")]
    [InlineData(Ecdsa521, "ecdsa-sha2-nistp521", "ECDSA", 521, "SHA256:SPVShEKLNip6SHIYgP6bnMdm/qQFOu6eeM0g9gCI/is", "ec521")]
    [InlineData(Rsa2048, "ssh-rsa", "RSA", 2048, "SHA256:hXA+7WmBPycCiXgaNWziDxiMdGj8dUffnr3vPhUXgrc", "rsa2048")]
    public void The_keys_of_openssh_and_their_fingerprints(string line, string type, string kind, int bits, string fingerprint, string comment)
    {
        var (key, problem) = SshKeys.Parse(line);
        Assert.Null(problem);
        Assert.NotNull(key);
        Assert.Equal(type, key.Type);
        Assert.Equal(kind, key.Kind);
        Assert.Equal(bits, key.Bits);
        Assert.Equal(fingerprint, key.Fingerprint);
        Assert.Equal(comment, key.Comment);
        Assert.Equal(line.Split(' ')[1], key.Base64);
    }

    [Fact]
    public void A_key_as_it_is_pasted_a_bom_line_ends_tabs_and_no_comment()
    {
        var (key, _) = SshKeys.Parse("﻿  " + Ed25519.Replace(' ', '\t') + "\r\n\r\n");
        Assert.Equal(Ed25519Fingerprint, key?.Fingerprint);

        var (bare, _) = SshKeys.Parse(string.Join(' ', Ed25519.Split(' ')[..2]));
        Assert.Equal(string.Empty, bare?.Comment);

        // a comment with spaces stays whole
        Assert.Equal("Ada Lovelace (laptop)", SshKeys.Parse(Ed25519.Replace("ada@engine", "Ada Lovelace (laptop)", StringComparison.Ordinal)).Key?.Comment);
    }

    [Fact]
    public void The_format_of_rfc_4716()
    {
        var blob = Ed25519.Split(' ')[1];
        var text = "---- BEGIN SSH2 PUBLIC KEY ----\r\nComment: \"Ada's \\\r\nlaptop\"\r\nx-tool: putty\r\n" + blob[..40] + "\r\n" + blob[40..] + "\r\n---- END SSH2 PUBLIC KEY ----\r\n";
        var (key, problem) = SshKeys.Parse(text);
        Assert.Null(problem);
        Assert.Equal(Ed25519Fingerprint, key!.Fingerprint);
        Assert.Equal("ssh-ed25519", key.Type);
        Assert.Equal("Ada's laptop", key.Comment);
    }

    [Fact]
    public void The_keys_of_security_keys()
    {
        var ed = Blob(w => w.Text("sk-ssh-ed25519@openssh.com").Bytes(new byte[32]).Text("ssh:"));
        var (key, problem) = SshKeys.Parse("sk-ssh-ed25519@openssh.com " + Convert.ToBase64String(ed) + " yubikey");
        Assert.Null(problem);
        Assert.Equal("ED25519-SK", key!.Kind);

        var point = new byte[65];
        point[0] = 4;
        var ec = Blob(w => w.Text("sk-ecdsa-sha2-nistp256@openssh.com").Text("nistp256").Bytes(point).Text("ssh:"));
        Assert.Equal("ECDSA-SK", SshKeys.Parse("sk-ecdsa-sha2-nistp256@openssh.com " + Convert.ToBase64String(ec)).Key?.Kind);

        // without its application it is no key of a security key
        var cut = Blob(w => w.Text("sk-ssh-ed25519@openssh.com").Bytes(new byte[32]));
        Assert.Equal(SshKeyProblem.Invalid, SshKeys.Parse("sk-ssh-ed25519@openssh.com " + Convert.ToBase64String(cut)).Problem);
    }

    [Theory]
    [InlineData("", SshKeyProblem.Empty)]
    [InlineData("   \n ", SshKeyProblem.Empty)]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAAAMwAAAAtzc2gtZW\n-----END OPENSSH PRIVATE KEY-----", SshKeyProblem.PrivateKey)]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA\n-----END RSA PRIVATE KEY-----", SshKeyProblem.PrivateKey)]
    [InlineData("PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none", SshKeyProblem.PrivateKey)]
    [InlineData(Ed25519 + "\n" + Ecdsa256, SshKeyProblem.Several)]
    [InlineData("from=\"10.0.0.1\",no-pty " + Ed25519, SshKeyProblem.Options)]
    [InlineData("ssh-ed25519-cert-v01@openssh.com AAAAIHNzaC1lZDI1NTE5LWNlcnQtdjAxQG9wZW5zc2guY29t", SshKeyProblem.Certificate)]
    [InlineData("ssh-dss AAAAB3NzaC1kc3MAAACBAP1", SshKeyProblem.Unsupported)]
    [InlineData(Rsa1024, SshKeyProblem.TooShort)]
    [InlineData("hello world", SshKeyProblem.Invalid)]
    [InlineData("ssh-ed25519", SshKeyProblem.Invalid)]
    [InlineData("ssh-ed25519 not*base64!", SshKeyProblem.Invalid)]
    [InlineData("ssh-ed25519 AAAAB3NzaC1yc2EAAAADAQABAAAAgQDCc9Pn1P55neR3MA5yvIYihL/MDGw01l9V7QAf8Bx/eKuGJoWVQ0hRiU66C4cnrQuGLwx0ZSA4s2fETfxxDNEe0VK1YhYEprZjhxV5M1OYUyPQ3IGQycMKfaOq97+A0iio0TkNVQUT8KkmxjWkIqPEDvhrWc/Wr6MTc+npjuRC5Q==", SshKeyProblem.Invalid)]
    [InlineData("ecdsa-sha2-nistp384 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBOR1xzOl1Khiwj6F1vTIGImoO1QNSW+BEAnsKcVBy69bopIYO34l6vkXogM9wp/qxfdTwtmpEmBWjgyjOLIvAqM=", SshKeyProblem.Invalid)]
    public void What_is_no_public_key(string text, SshKeyProblem expected)
    {
        var (key, problem) = SshKeys.Parse(text);
        Assert.Null(key);
        Assert.Equal(expected, problem);
    }

    [Fact]
    public void A_blob_that_does_not_fit_its_type()
    {
        // a key of 31 bytes, bytes after the key, a length past the end, a point of another curve, an even exponent
        Assert.Equal(SshKeyProblem.Invalid, Problem("ssh-ed25519", w => w.Text("ssh-ed25519").Bytes(new byte[31])));
        Assert.Equal(SshKeyProblem.Invalid, Problem("ssh-ed25519", w => w.Text("ssh-ed25519").Bytes(new byte[32]).Raw([1, 2, 3])));
        Assert.Equal(SshKeyProblem.Invalid, Problem("ssh-ed25519", w => w.Text("ssh-ed25519").Raw([0, 0, 1, 0, 9])));
        var point = new byte[65];
        point[0] = 4;
        Assert.Equal(SshKeyProblem.Invalid, Problem("ecdsa-sha2-nistp256", w => w.Text("ecdsa-sha2-nistp256").Text("nistp384").Bytes(point)));
        point[0] = 2;
        Assert.Equal(SshKeyProblem.Invalid, Problem("ecdsa-sha2-nistp256", w => w.Text("ecdsa-sha2-nistp256").Text("nistp256").Bytes(point)));
        var modulus = new byte[257];
        modulus[1] = 0xC0;
        Assert.Equal(SshKeyProblem.Invalid, Problem("ssh-rsa", w => w.Text("ssh-rsa").Bytes([1, 0, 0]).Bytes(modulus)));
        Assert.Null(Problem("ssh-rsa", w => w.Text("ssh-rsa").Bytes([1, 0, 1]).Bytes(modulus)));
    }

    [Fact]
    public void Every_problem_has_its_message()
        => Assert.All(Enum.GetValues<SshKeyProblem>(), p => Assert.True(TextCatalog.Entries.ContainsKey("Keys.Problem." + p), p.ToString()));

    [Theory]
    [InlineData("git-upload-pack '/ada/engine.git'", GitProtocol.UploadPack, "ada", "engine.git")]
    [InlineData("git-upload-pack 'ada/engine.git'", GitProtocol.UploadPack, "ada", "engine.git")]
    [InlineData("git-receive-pack '/ada/engine.git'", GitProtocol.ReceivePack, "ada", "engine.git")]
    [InlineData("git receive-pack 'ada/engine'", GitProtocol.ReceivePack, "ada", "engine")]
    [InlineData("git-upload-pack /ada/engine.git/", GitProtocol.UploadPack, "ada", "engine.git")]
    public void The_commands_of_git_over_ssh(string command, string service, string owner, string repo)
    {
        var parsed = GitProtocol.ParseSshCommand(command);
        Assert.NotNull(parsed);
        Assert.Equal(service, parsed.Service);
        Assert.Equal(owner, parsed.Owner);
        Assert.Equal(repo, parsed.Repository);
        Assert.Equal(service == GitProtocol.ReceivePack, parsed.IsPush);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ls /")]
    [InlineData("git-upload-archive '/ada/engine.git'")]
    [InlineData("git-upload-pack '/ada/engine.git'; rm -rf /")]
    [InlineData("git-upload-pack '/ada/../../etc/engine.git'")]
    [InlineData("git-upload-pack '~/engine.git'")]
    [InlineData("git-upload-pack 'engine.git'")]
    [InlineData("git-upload-pack 'a/b/c.git'")]
    [InlineData("git-upload-pack 'ada/en'\\''gine.git'")]
    [InlineData("git-upload-pack '/ada/engine.git")]
    [InlineData("git-receive-pack 'ada/eng ine'")]
    public void What_git_over_ssh_does_not_run(string? command) => Assert.Null(GitProtocol.ParseSshCommand(command));

    [Fact]
    public void The_addresses_of_ssh()
    {
        Assert.Equal("ssh://git@git.example.com:7022/ada/engine.git", SshServer.CloneUrl("https://git.example.com", "git", 7022, "ada/engine"));
        Assert.Equal("git@git.example.com:ada/engine.git", SshServer.CloneUrl("https://git.example.com:8443/sub", "git", 22, "ada/engine"));
        Assert.Equal("ssh://git@[::1]:7022/ada/engine.git", SshServer.CloneUrl("http://[::1]:7084", "git", 7022, "ada/engine"));
        Assert.Equal("ssh -T -p 7022 git@localhost", SshServer.TestCommand("http://localhost:7084", "git", 7022));
        Assert.Equal("ssh -T git@git.example.com", SshServer.TestCommand("https://git.example.com", "git", 22));

        Assert.Equal("http://127.0.0.1:7084", SshServer.InternalUrl(["http://[::]:7084"]));
        Assert.Equal("http://127.0.0.1:7084", SshServer.InternalUrl(["https://[::]:7443", "http://+:7084"]));
        Assert.Equal("http://127.0.0.1:5000", SshServer.InternalUrl(["http://localhost:5000"]));
        Assert.Null(SshServer.InternalUrl(["http://10.0.0.5:7084"]));
        Assert.Null(SshServer.InternalUrl([]));
    }

    [Theory]
    [InlineData("7122", 7122)]
    [InlineData(" 22 ", 22)]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("0", null)]
    [InlineData("65536", null)]
    [InlineData("-22", null)]
    [InlineData("+22", null)]
    [InlineData("22.0", null)]
    [InlineData("2 2", null)]
    [InlineData("ssh", null)]
    public void The_port_a_broker_sets_for_the_clone_addresses(string? text, int? port)
    {
        var options = new SshOptions { PublicPort = text };
        Assert.Equal(port, options.FixedPublicPort);

        // empty is not set; anything else that is no port is ignored with a warning at the start
        Assert.Equal(port is null && !string.IsNullOrWhiteSpace(text), options.PublicPortIsInvalid);
    }

    [Fact]
    public void Ssh_PublicPort_is_read_from_the_configuration_and_a_wrong_value_does_not_stop_the_start()
    {
        static SshOptions Bind(string value) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ssh:PublicPort"] = value }).Build()
            .GetSection("Ssh").Get<SshOptions>()!;

        Assert.Equal(7122, Bind("7122").FixedPublicPort);
        Assert.Null(Bind(string.Empty).FixedPublicPort);
        var wrong = Bind("seven");
        Assert.Null(wrong.FixedPublicPort);
        Assert.True(wrong.PublicPortIsInvalid);
    }

    [DbFact]
    public async Task The_port_of_the_configuration_wins_over_the_one_of_System()
    {
        await using var t = await TestDatabase.CreateAsync();
        var platform = new MatPlatform.MatPlatformSettings { AppId = "matgit" };
        var admin = Actor.System("test");
        var plain = new SshServer("/data/ssh", new SshOptions(), null!, null!, NullLogger<SshServer>.Instance);
        var broker = new SshServer("/data/ssh", new SshOptions { PublicPort = "7122" }, null!, null!, NullLogger<SshServer>.Instance);
        var empty = new SshServer("/data/ssh", new SshOptions { PublicPort = "" }, null!, null!, NullLogger<SshServer>.Instance);
        Assert.Null(plain.FixedPublicPort);
        Assert.Equal(7122, broker.FixedPublicPort);

        // nothing set: the port sshd listens on; then the one of System; the configuration wins over both
        Assert.Equal(7022, await plain.PublicPortAsync(t.Db, CancellationToken.None));
        Assert.Null(await Instance.SaveSettingsAsync(t.Db, platform, plain.FixedPublicPort, admin, new SettingsChange(SshPort: 22)));
        Assert.Equal(22, await plain.PublicPortAsync(t.Db, CancellationToken.None));
        Assert.Equal(22, await empty.PublicPortAsync(t.Db, CancellationToken.None));
        Assert.Equal(7122, await broker.PublicPortAsync(t.Db, CancellationToken.None));

        // while it is set, System shows it as fixed, and a change (also a wrong one) leaves the stored port as it is
        var fixedPort = await Instance.SettingsAsync(t.Db, platform, broker.FixedPublicPort);
        Assert.Equal((7122, true), (fixedPort.SshPort, fixedPort.SshPortFixed));
        Assert.Null(await Instance.SaveSettingsAsync(t.Db, platform, broker.FixedPublicPort, admin, new SettingsChange(SshPort: 0)));
        Assert.Null(await Instance.SaveSettingsAsync(t.Db, platform, broker.FixedPublicPort, admin, new SettingsChange(SshPort: 70000, DefaultBranch: "trunk")));
        t.Db.ChangeTracker.Clear();
        var stored = await Instance.SettingsAsync(t.Db, platform, null);
        Assert.Equal((22, false, "trunk"), (stored.SshPort, stored.SshPortFixed, stored.DefaultBranch));

        // without it a wrong port is refused as before
        Assert.Equal("SshPort", (await Instance.SaveSettingsAsync(t.Db, platform, null, admin, new SettingsChange(SshPort: 70000)))?.Field);
    }

    [Fact]
    public void What_a_push_over_ssh_updated_as_post_receive_says_it()
    {
        const string zero = "0000000000000000000000000000000000000000";
        const string a = "1111111111111111111111111111111111111111";
        const string b = "2222222222222222222222222222222222222222";
        var sha256 = new string('3', 64);
        var lines = string.Join('\n',
            $"{zero} {a} refs/heads/feature",       // created
            $"{a} {b} refs/heads/main",             // moved
            $"{b} {zero} refs/tags/v1",             // deleted
            $"{zero} {sha256} refs/heads/sha256",   // a repository of SHA-256
            $"{a} {b} refs/heads/main",             // twice: once
            $"{a} {a} refs/heads/same",             // not moved
            $"{zero} {a} refs/pull/1/head",         // not a branch or a tag
            $"{zero} {a} refs/heads/bad..name",     // not a name of git
            $"{zero} {a.ToUpperInvariant()}A refs/heads/upper",
            "garbage",
            string.Empty);

        var changes = PushEvents.FromPostReceive(lines + "\r\n");
        Assert.Equal(
            [new RefChange("refs/heads/feature", null, a), new RefChange("refs/heads/main", a, b), new RefChange("refs/tags/v1", b, null), new RefChange("refs/heads/sha256", null, sha256)],
            changes);
        Assert.Empty(PushEvents.FromPostReceive(string.Empty));
        Assert.Contains("exec cat > \"$MATGIT_PUSHED\"", SshServer.PostReceive, StringComparison.Ordinal);
    }

    [Fact]
    public void The_ssh_address_of_the_context_for_the_api_and_the_payloads()
    {
        var running = new GitContext(null!, null!, BaseUrl: "https://git.example.com", Ssh: new SshAddress("git", 7022));
        Assert.Equal("ssh://git@git.example.com:7022/ada/engine.git", running.SshUrlOf("ada/engine"));
        Assert.Equal("git@git.example.com:ada/engine.git", (running with { Ssh = new SshAddress("git", 22) }).SshUrlOf("ada/engine"));

        // while sshd does not run, ssh_url is empty (as Gitea answers with SSH off)
        Assert.Equal(string.Empty, new GitContext(null!, null!, BaseUrl: "https://git.example.com").SshUrlOf("ada/engine"));
    }

    [DbFact]
    public async Task The_links_of_a_push_over_ssh_take_the_public_address_else_the_one_an_administrator_opened()
    {
        await using var t = await TestDatabase.CreateAsync();

        // the helper calls on the loopback address: the last resort, still absolute
        var helper = Request("127.0.0.1:7084");
        Assert.Equal("http://127.0.0.1:7084", await Instance.BackgroundBaseUrlAsync(t.Db, helper));

        // only an administrator's page decides it (anybody can send another Host), and only a GET
        await Instance.RememberUrlAsync(t.Db, Request("evil.example"), isAdmin: false);
        await Instance.RememberUrlAsync(t.Db, Request("evil.example", "POST", "https"), isAdmin: true);
        Assert.Equal("http://127.0.0.1:7084", await Instance.BackgroundBaseUrlAsync(t.Db, helper));
        await Instance.RememberUrlAsync(t.Db, Request("git.example.com", "GET", "https"), isAdmin: true);
        Assert.Equal("https://git.example.com", await Instance.BackgroundBaseUrlAsync(t.Db, helper));

        // the public address wins, and while it is set nothing else is remembered
        var settings = await SettingsStore.LoadAsync(t.Db);
        settings.PublicUrl = "https://code.example.org/";
        await t.Db.SaveChangesAsync();
        await Instance.RememberUrlAsync(t.Db, Request("other.example", "GET", "https"), isAdmin: true);
        Assert.Equal("https://code.example.org", await Instance.BackgroundBaseUrlAsync(t.Db, helper));
        Assert.Equal("https://git.example.com", (await SettingsStore.LoadAsync(t.Db)).SeenUrl);
    }

    private static DefaultHttpContext Request(string host, string method = "GET", string scheme = "http")
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(new MatPlatform.MatPlatformSettings { AppId = "matgit" }).BuildServiceProvider(),
        };
        http.Request.Scheme = scheme;
        http.Request.Host = new HostString(host);
        http.Request.Method = method;
        return http;
    }

    [Fact]
    public void Sshd_takes_keys_only_and_runs_only_the_helper()
    {
        var config = SshServer.Config("/data/ssh", 7022, "git", "/usr/share/dotnet/dotnet /app/MatGit.dll --ssh").Split('\n');
        Assert.Contains("Port 7022", config);
        Assert.Contains("AllowUsers git", config);
        Assert.Contains("AuthenticationMethods publickey", config);
        Assert.Contains("PasswordAuthentication no", config);
        Assert.Contains("KbdInteractiveAuthentication no", config);
        Assert.Contains("AuthorizedKeysFile none", config);
        Assert.Contains("AuthorizedKeysCommand /usr/share/dotnet/dotnet /app/MatGit.dll --ssh keys /data/ssh %t %k", config);
        Assert.Contains("AuthorizedKeysCommandUser git", config);
        Assert.Contains("DisableForwarding yes", config);
        Assert.Contains("PermitTTY no", config);
        Assert.Contains("HostKey /data/ssh/ssh_host_ed25519_key", config);
        Assert.Contains("AcceptEnv GIT_PROTOCOL", config);

        var server = new SshServer("/data/ssh", new SshOptions { Helper = "/usr/local/bin/matgit-ssh" }, null!, null!, NullLogger<SshServer>.Instance);
        var key = SshKeys.Parse(Ed25519).Key!;
        Assert.Equal($"restrict,command=\"/usr/local/bin/matgit-ssh serve /data/ssh 42\" ssh-ed25519 {key.Base64}", server.AuthorizedLine(42, key));

        // the secret of the helper counts only once it was written for the helper
        Assert.False(server.IsSecret(new string('0', 64)));
    }

    [DbFact]
    public async Task The_keys_of_a_person()
    {
        await using var t = await TestDatabase.CreateAsync();
        var db = t.Db;
        var ada = await t.AddUserAsync("Ada");
        var bob = await t.AddUserAsync("Bob");
        var actor = await t.ActorAsync(ada);

        // an empty name takes the comment of the key
        var (key, error) = await SshKeys.AddAsync(db, actor, "", Ed25519, TokenScope.Write, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("ada@engine", key!.Name);
        Assert.Equal(Ed25519Fingerprint, key.Fingerprint);
        Assert.Contains(await db.Activities.AsNoTracking().Select(a => a.Action).ToListAsync(), a => a == "sshkey");

        // the same key again: by the same person, and by somebody else
        var (_, own) = await SshKeys.AddAsync(db, actor, "again", Ed25519, TokenScope.Write, CancellationToken.None);
        Assert.Equal("Key", own!.Field);
        var (_, other) = await SshKeys.AddAsync(db, await t.ActorAsync(bob), "mine", Ed25519, TokenScope.Write, CancellationToken.None);
        Assert.Equal("Key", other!.Field);
        Assert.NotEqual(own.Message, other.Message);

        // a private key is refused, and so is a name that is too long
        var (_, secret) = await SshKeys.AddAsync(db, actor, "oops", "-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n-----END OPENSSH PRIVATE KEY-----", TokenScope.Write, CancellationToken.None);
        Assert.Equal("Key", secret!.Field);
        var (_, name) = await SshKeys.AddAsync(db, actor, new string('x', 121), Ecdsa256, TokenScope.Write, CancellationToken.None);
        Assert.Equal("Name", name!.Field);

        var (ci, _) = await SshKeys.AddAsync(db, actor, "CI", Ecdsa256, TokenScope.Read, CancellationToken.None);
        Assert.Equal(2, (await SshKeys.ListAsync(db, ada.Id, CancellationToken.None)).Count);
        Assert.Empty(await SshKeys.ListAsync(db, bob.Id, CancellationToken.None));
        Assert.Equal(256, (await SshKeys.GetAsync(db, ada.Id, ci!.Id, CancellationToken.None))!.Bits);

        // who signs in: the key sshd asks about, the person of a key (a read-only key reads only)
        var found = await SshKeys.FindForSignInAsync(db, "ssh-ed25519", Ed25519.Split(' ')[1], CancellationToken.None);
        Assert.Equal(key.Id, found?.Id);
        Assert.Null(await SshKeys.FindForSignInAsync(db, "ssh-rsa", Ed25519.Split(' ')[1], CancellationToken.None));
        Assert.Null(await SshKeys.FindForSignInAsync(db, "ssh-rsa", Rsa2048.Split(' ')[1], CancellationToken.None));
        var signedIn = await SshKeys.AuthenticateAsync(db, key.Id, CancellationToken.None);
        Assert.Equal(ada.Id, signedIn?.UserId);
        Assert.False(signedIn!.ReadOnly);
        Assert.True((await SshKeys.AuthenticateAsync(db, ci.Id, CancellationToken.None))!.ReadOnly);
        Assert.NotNull((await SshKeys.GetAsync(db, ada.Id, key.Id, CancellationToken.None))!.LastUsed);

        // only the person renames or deletes a key
        Assert.NotNull(await SshKeys.UpdateAsync(db, await t.ActorAsync(bob), key.Id, "taken", TokenScope.Read, CancellationToken.None));
        Assert.Null(await SshKeys.UpdateAsync(db, actor, key.Id, "Laptop", TokenScope.Read, CancellationToken.None));
        db.ChangeTracker.Clear();
        var renamed = await SshKeys.GetAsync(db, ada.Id, key.Id, CancellationToken.None);
        Assert.Equal(("Laptop", TokenScope.Read), (renamed!.Name, renamed.Scope));
        Assert.False(await SshKeys.DeleteAsync(db, bob.Id, key.Id, CancellationToken.None));
        Assert.True(await SshKeys.DeleteAsync(db, ada.Id, key.Id, CancellationToken.None));
        Assert.Null(await SshKeys.FindForSignInAsync(db, "ssh-ed25519", Ed25519.Split(' ')[1], CancellationToken.None));

        // a deactivated account signs in with none of its keys
        await db.Users.Where(u => u.Id == ada.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        Assert.Null(await SshKeys.FindForSignInAsync(db, "ecdsa-sha2-nistp256", Ecdsa256.Split(' ')[1], CancellationToken.None));
        Assert.Null(await SshKeys.AuthenticateAsync(db, ci.Id, CancellationToken.None));
    }

    private static SshKeyProblem? Problem(string type, Action<Wire> build) => SshKeys.Parse(type + " " + Convert.ToBase64String(Blob(build))).Problem;

    private static byte[] Blob(Action<Wire> build)
    {
        var wire = new Wire();
        build(wire);
        return wire.ToArray();
    }

    /// <summary>Writes the wire format of SSH (a 32-bit length, big-endian, then the bytes).</summary>
    private sealed class Wire
    {
        private readonly MemoryStream _data = new();

        public Wire Text(string text) => Bytes(Encoding.ASCII.GetBytes(text));

        public Wire Bytes(byte[] value)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
            _data.Write(length);
            _data.Write(value);
            return this;
        }

        public Wire Raw(byte[] value)
        {
            _data.Write(value);
            return this;
        }

        public byte[] ToArray() => _data.ToArray();
    }
}
