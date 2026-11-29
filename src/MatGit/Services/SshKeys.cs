using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>Why a text is not a public key MatGit takes (the message is <c>Keys.Problem.&lt;name&gt;</c>).</summary>
public enum SshKeyProblem
{
    Empty,

    /// <summary>A private key was pasted (it must never leave the machine).</summary>
    PrivateKey,

    /// <summary>More than one key.</summary>
    Several,

    /// <summary>A line of <c>authorized_keys</c> with options in front of the key.</summary>
    Options,

    /// <summary>A certificate (<c>…-cert-v01@openssh.com</c>): MatGit takes the key itself.</summary>
    Certificate,

    /// <summary>DSA: too weak, and OpenSSH no longer takes it.</summary>
    Unsupported,

    /// <summary>RSA with fewer than <see cref="SshKeys.MinRsaBits"/> bits.</summary>
    TooShort,

    /// <summary>Not a public key of a known type, or its content does not fit its type.</summary>
    Invalid,
}

/// <summary>A public key as OpenSSH writes it: its type, its blob (the wire format of RFC 4253) and the comment after it.</summary>
public sealed record SshPublicKey(string Type, byte[] Blob, string Comment, int Bits)
{
    public string Base64 => Convert.ToBase64String(Blob);

    /// <summary>As <c>ssh-keygen -l</c> shows it: <c>SHA256:</c> and the unpadded base64 of the hash of the blob.</summary>
    public string Fingerprint => SshKeys.FingerprintOf(Blob);

    /// <summary>ED25519, ECDSA, RSA, ED25519-SK or ECDSA-SK.</summary>
    public string Kind => SshKeys.KindOf(Type);
}

/// <summary>A key in the list of its person.</summary>
public sealed record SshKeyRow(long Id, string Name, string KeyType, string Fingerprint, int Bits, TokenScope Scope, DateTime Created, DateTime? LastUsed)
{
    public string Kind => SshKeys.KindOf(KeyType);
}

/// <summary>
/// The public SSH keys of the people: git over SSH signs in with them (the server is OpenSSH, see <c>Git/SshServer</c>). A person manages only their own; a key does
/// what its person may (<see cref="Permissions"/>), one with <see cref="TokenScope.Read"/> only clones and pulls. A key belongs to one person (its fingerprint is
/// unique), so the key alone says who signs in. The parser takes the one-line format of OpenSSH (<c>ssh-ed25519 AAAA… comment</c>) and RFC 4716 (PuTTYgen, some
/// tools), checks that the blob fits its type, and refuses private keys, DSA, RSA under 2048 bits and certificates.
/// </summary>
public static class SshKeys
{
    public const int MaxPerPerson = 50;

    public const int MinRsaBits = 2048;

    private const int MaxText = 16 * 1024;

    private static readonly string[] Types =
    [
        "ssh-ed25519", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "ssh-rsa", "sk-ssh-ed25519@openssh.com",
        "sk-ecdsa-sha2-nistp256@openssh.com",
    ];

    /// <summary>The key of a text, or why it is none.</summary>
    public static (SshPublicKey? Key, SshKeyProblem? Problem) Parse(string? text)
    {
        text = (text ?? string.Empty).Replace("﻿", string.Empty, StringComparison.Ordinal).Trim();
        if (text.Length == 0)
        {
            return (null, SshKeyProblem.Empty);
        }

        if (text.Contains("PRIVATE KEY", StringComparison.Ordinal) || text.StartsWith("PuTTY-User-Key-File", StringComparison.Ordinal))
        {
            return (null, SshKeyProblem.PrivateKey);
        }

        if (text.Length > MaxText)
        {
            return (null, SshKeyProblem.Invalid);
        }

        if (text.StartsWith("---- BEGIN SSH2 PUBLIC KEY ----", StringComparison.Ordinal))
        {
            return ParseRfc4716(text);
        }

        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 1)
        {
            return (null, SshKeyProblem.Several);
        }

        var parts = lines[0].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (!IsType(parts[0]))
        {
            // options first (from="…",no-pty ssh-ed25519 AAAA…): the key must come alone, MatGit decides what it may
            if (parts.Skip(1).Any(IsType))
            {
                return (null, SshKeyProblem.Options);
            }

            return (null, Problem(parts[0]));
        }

        if (parts.Length < 2)
        {
            return (null, SshKeyProblem.Invalid);
        }

        var blob = new byte[parts[1].Length];
        if (!Convert.TryFromBase64String(parts[1], blob, out var length))
        {
            return (null, SshKeyProblem.Invalid);
        }

        return Check(parts[0], blob[..length], string.Join(' ', parts.Skip(2)));
    }

    /// <summary><c>SHA256:</c> and the unpadded base64 of the SHA-256 of the blob (what <c>ssh-keygen -l</c> and the log of sshd show).</summary>
    public static string FingerprintOf(byte[] blob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');

    /// <summary>The short name of a type, as <c>ssh-keygen -l</c> writes it.</summary>
    public static string KindOf(string type) => type switch
    {
        "ssh-ed25519" => "ED25519",
        "sk-ssh-ed25519@openssh.com" => "ED25519-SK",
        "sk-ecdsa-sha2-nistp256@openssh.com" => "ECDSA-SK",
        "ssh-rsa" => "RSA",
        _ when type.StartsWith("ecdsa-", StringComparison.Ordinal) => "ECDSA",
        _ => type,
    };

    public static async Task<List<SshKeyRow>> ListAsync(AppDbContext db, long userId, CancellationToken ct)
    {
        var rows = await db.SshKeys.AsNoTracking().Where(k => k.UserId == userId).OrderByDescending(k => k.CreateDate)
            .Select(k => new { k.Id, k.Name, k.KeyType, k.PublicKey, k.Fingerprint, k.Scope, k.CreateDate, k.LastUsedDate }).ToListAsync(ct);
        return [.. rows.Select(k => new SshKeyRow(k.Id, k.Name, k.KeyType, k.Fingerprint, Parse(k.KeyType + " " + k.PublicKey).Key?.Bits ?? 0, k.Scope, k.CreateDate, k.LastUsedDate))];
    }

    /// <summary>A key of the person; null when it is not theirs or not there.</summary>
    public static async Task<SshKeyRow?> GetAsync(AppDbContext db, long userId, long id, CancellationToken ct)
        => (await ListAsync(db, userId, ct)).FirstOrDefault(k => k.Id == id);

    /// <summary>Adds a key of the person; an empty name takes the comment of the key. Answers the key, or the message for the field that is wrong.</summary>
    public static async Task<(SshKeyRow? Key, FieldError? Error)> AddAsync(AppDbContext db, Actor actor, string? name, string? text, TokenScope scope, CancellationToken ct)
    {
        if (actor.UserId is not { } userId || actor.ReadOnly)
        {
            return (null, new FieldError(string.Empty, Text.T("Common.NotAllowed")));
        }

        var (key, problem) = Parse(text);
        if (key is null)
        {
            return (null, new FieldError("Key", Text.T("Keys.Problem." + problem)));
        }

        name = (name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            name = key.Comment.Trim();
            name = name.Length > 120 ? name[..120] : name;
        }

        if (name.Length is 0 or > 120)
        {
            return (null, new FieldError("Name", Text.T("Common.NameRequired")));
        }

        if (!Enum.IsDefined(scope))
        {
            return (null, new FieldError("Scope", Text.T("Tokens.Scope.Invalid")));
        }

        if (await db.SshKeys.CountAsync(k => k.UserId == userId, ct) >= MaxPerPerson)
        {
            return (null, new FieldError("Key", Text.T("Keys.TooMany", MaxPerPerson)));
        }

        var fingerprint = key.Fingerprint;
        var clash = await db.SshKeys.AsNoTracking().Where(k => k.Fingerprint == fingerprint)
            .Select(k => new { k.Id, k.UserId, k.Name, Alive = db.Users.Any(u => u.Id == k.UserId) }).FirstOrDefaultAsync(ct);
        if (clash is not null)
        {
            if (clash.Alive)
            {
                return (null, new FieldError("Key", clash.UserId == userId ? Text.T("Keys.Duplicate.Own", clash.Name) : Text.T("Keys.Duplicate")));
            }

            // the key of an account that was deleted: it signs nobody in any more, and its person may use it again
            await db.SshKeys.Where(k => k.Id == clash.Id).ExecuteDeleteAsync(ct);
        }

        var row = new SshKey { UserId = userId, Name = name, KeyType = key.Type, PublicKey = key.Base64, Fingerprint = fingerprint, Scope = scope };
        db.SshKeys.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // the same key at the same moment from another request
            db.Entry(row).State = EntityState.Detached;
            return (null, new FieldError("Key", Text.T("Keys.Duplicate")));
        }

        await ActivityLog.AddAsync(db, actor, "sshkey", null, name, $"{key.Kind} {fingerprint}", null, ct);
        return (new SshKeyRow(row.Id, row.Name, row.KeyType, row.Fingerprint, key.Bits, row.Scope, row.CreateDate, null), null);
    }

    /// <summary>Renames a key of the person or changes what it may; null when it worked.</summary>
    public static async Task<FieldError?> UpdateAsync(AppDbContext db, Actor actor, long id, string? name, TokenScope scope, CancellationToken ct)
    {
        if (actor.UserId is not { } userId || actor.ReadOnly)
        {
            return new FieldError(string.Empty, Text.T("Common.NotAllowed"));
        }

        name = (name ?? string.Empty).Trim();
        if (name.Length is 0 or > 120)
        {
            return new FieldError("Name", Text.T("Common.NameRequired"));
        }

        if (!Enum.IsDefined(scope))
        {
            return new FieldError("Scope", Text.T("Tokens.Scope.Invalid"));
        }

        var key = await db.SshKeys.FirstOrDefaultAsync(k => k.Id == id && k.UserId == userId, ct);
        if (key is null)
        {
            return new FieldError(string.Empty, Text.T("Common.NotAllowed"));
        }

        key.Name = name;
        key.Scope = scope;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Removes a key of the person; false when it is not theirs or not there. Git with it stops at once (sshd asks for every sign-in).</summary>
    public static async Task<bool> DeleteAsync(AppDbContext db, long userId, long id, CancellationToken ct)
        => await db.SshKeys.Where(k => k.UserId == userId && k.Id == id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>
    /// The key sshd asks about (its type and base64, as <c>AuthorizedKeysCommand</c> gets them as <c>%t %k</c>) and its id, when it belongs to an active person.
    /// </summary>
    public static async Task<(SshPublicKey Key, long Id)?> FindForSignInAsync(AppDbContext db, string? type, string? base64, CancellationToken ct)
    {
        var (key, _) = Parse($"{type} {base64}");
        if (key is null || key.Type != type)
        {
            return null;
        }

        var fingerprint = key.Fingerprint;
        var id = await db.SshKeys.AsNoTracking().Where(k => k.Fingerprint == fingerprint && k.User!.IsActive).Select(k => (long?)k.Id).FirstOrDefaultAsync(ct);
        return id is { } found ? (key, found) : null;
    }

    /// <summary>The person of a key that signed in over SSH (the account active), maybe only reading; notes when it was used.</summary>
    public static async Task<Actor?> AuthenticateAsync(AppDbContext db, long id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var row = await db.SshKeys.AsNoTracking().Where(k => k.Id == id && k.User!.IsActive)
            .Select(k => new { k.Scope, k.User, UserName = k.User!.Owner!.Name, k.LastUsedDate }).FirstOrDefaultAsync(ct);
        if (row?.User is null)
        {
            return null;
        }

        if (row.LastUsedDate is null || row.LastUsedDate < now.AddMinutes(-5))
        {
            await db.SshKeys.Where(k => k.Id == id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedDate, now), ct);
        }

        return Actor.Of(row.User, row.UserName, row.Scope == TokenScope.Read);
    }

    private static bool IsType(string word) => Types.Contains(word, StringComparer.Ordinal);

    private static SshKeyProblem Problem(string word)
        => word switch
        {
            "ssh-dss" => SshKeyProblem.Unsupported,
            _ when word.EndsWith("-cert-v01@openssh.com", StringComparison.Ordinal) => SshKeyProblem.Certificate,
            _ => SshKeyProblem.Invalid,
        };

    /// <summary>The format of RFC 4716: a head and a foot line, headers (<c>Comment: "…"</c>, continued with a backslash), the blob in base64 lines.</summary>
    private static (SshPublicKey? Key, SshKeyProblem? Problem) ParseRfc4716(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        var end = Array.FindIndex(lines, l => l.StartsWith("---- END SSH2 PUBLIC KEY ----", StringComparison.Ordinal));
        if (end < 0 || lines.Skip(end + 1).Any(l => l.Length > 0))
        {
            return (null, end < 0 ? SshKeyProblem.Invalid : SshKeyProblem.Several);
        }

        var comment = string.Empty;
        var body = new StringBuilder();
        var continued = false;
        string? header = null;
        for (var i = 1; i < end; i++)
        {
            var line = lines[i];
            if (continued || line.Contains(':', StringComparison.Ordinal))
            {
                header = continued ? header + line : line;
                continued = header.EndsWith('\\');
                if (continued)
                {
                    header = header[..^1];
                }
                else if (header.StartsWith("Comment:", StringComparison.OrdinalIgnoreCase))
                {
                    comment = header["Comment:".Length..].Trim().Trim('"');
                }

                continue;
            }

            body.Append(line);
        }

        var blob = new byte[body.Length];
        if (body.Length == 0 || !Convert.TryFromBase64String(body.ToString(), blob, out var length))
        {
            return (null, SshKeyProblem.Invalid);
        }

        blob = blob[..length];
        var reader = new WireReader(blob);
        var type = reader.Text();
        if (type is null)
        {
            return (null, SshKeyProblem.Invalid);
        }

        return IsType(type) ? Check(type, blob, comment) : (null, Problem(type));
    }

    /// <summary>The blob must be the key of its type, field by field, and nothing after it.</summary>
    private static (SshPublicKey? Key, SshKeyProblem? Problem) Check(string type, byte[] blob, string comment)
    {
        var reader = new WireReader(blob);
        var inner = reader.Text();
        if (inner != type)
        {
            return (null, inner is not null && inner.EndsWith("-cert-v01@openssh.com", StringComparison.Ordinal) ? SshKeyProblem.Certificate : SshKeyProblem.Invalid);
        }

        int bits;
        switch (type)
        {
            case "ssh-ed25519":
            case "sk-ssh-ed25519@openssh.com":
                if (reader.Bytes()?.Length != 32)
                {
                    return (null, SshKeyProblem.Invalid);
                }

                bits = 256;
                break;
            case "ssh-rsa":
                var exponent = reader.Bytes();
                var modulus = reader.Bytes();
                if (exponent is null || modulus is null || BitLength(exponent) is < 2 or > 64 || (exponent[^1] & 1) == 0)
                {
                    return (null, SshKeyProblem.Invalid);
                }

                bits = BitLength(modulus);
                if (bits > 16384)
                {
                    return (null, SshKeyProblem.Invalid);
                }

                if (bits < MinRsaBits)
                {
                    return (null, SshKeyProblem.TooShort);
                }

                break;
            default:
                // ecdsa-sha2-nistp256/384/521 and sk-ecdsa-sha2-nistp256@openssh.com: the curve again, then the point (uncompressed: 0x04, x, y)
                var curve = type.StartsWith("sk-", StringComparison.Ordinal) ? "nistp256" : type["ecdsa-sha2-".Length..];
                bits = curve switch { "nistp256" => 256, "nistp384" => 384, _ => 521 };
                var size = 1 + (2 * ((bits + 7) / 8));
                var point = reader.Text() == curve ? reader.Bytes() : null;
                if (point is null || point.Length != size || point[0] != 0x04)
                {
                    return (null, SshKeyProblem.Invalid);
                }

                break;
        }

        // a key of a security key (FIDO) also names its application (ssh: by default)
        if (type.StartsWith("sk-", StringComparison.Ordinal) && reader.Text() is not { Length: > 0 })
        {
            return (null, SshKeyProblem.Invalid);
        }

        return reader.AtEnd ? (new SshPublicKey(type, blob, comment, bits), null) : (null, SshKeyProblem.Invalid);
    }

    /// <summary>The bits of a positive mpint (big-endian; leading zero bytes do not count).</summary>
    private static int BitLength(byte[] value)
    {
        var i = 0;
        while (i < value.Length && value[i] == 0)
        {
            i++;
        }

        if (i == value.Length)
        {
            return 0;
        }

        return ((value.Length - i - 1) * 8) + (8 - System.Numerics.BitOperations.LeadingZeroCount((uint)value[i]) + 24);
    }

    /// <summary>Reads the fields of the wire format: a 32-bit length, big-endian, then that many bytes.</summary>
    private sealed class WireReader(byte[] data)
    {
        private int _at;

        public bool AtEnd => _at == data.Length;

        public byte[]? Bytes()
        {
            if (data.Length - _at < 4)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_at));
            if (length > data.Length - _at - 4)
            {
                return null;
            }

            var value = data.AsSpan(_at + 4, (int)length).ToArray();
            _at += 4 + (int)length;
            return value;
        }

        public string? Text() => Bytes() is { } bytes ? Encoding.ASCII.GetString(bytes) : null;
    }
}
