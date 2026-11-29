using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MatGit.Tests;

/// <summary>A test that needs PostgreSQL: it runs when <c>MATGIT_TEST_DB</c> names a server (an administrator connection string), else it is skipped.</summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (TestDatabase.Admin is null)
        {
            Skip = "MATGIT_TEST_DB is not set (a PostgreSQL connection string with the right to create databases).";
        }
    }
}

/// <summary>
/// A database of its own for one test, migrated like the real one (so the migrations are tested too), dropped afterwards; with a folder of its own for the
/// repositories (<see cref="Context"/>).
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _name = "matgit_t_" + Guid.NewGuid().ToString("N")[..12];

    private TestDatabase()
    {
    }

    public static string? Admin => Environment.GetEnvironmentVariable("MATGIT_TEST_DB");

    public AppDbContext Db { get; private set; } = null!;

    public string Data { get; } = Path.Combine(Path.GetTempPath(), "matgit-tests", Guid.NewGuid().ToString("N")[..12]);

    /// <summary>The context of the business layer on this database and a folder of repositories of its own.</summary>
    public GitContext Context { get; private set; } = null!;

    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>A new database; <paramref name="migrate"/> = false leaves it empty (a test of a migration takes it step by step).</summary>
    public static async Task<TestDatabase> CreateAsync(bool migrate = true)
    {
        var test = new TestDatabase();
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{test._name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        test.ConnectionString = new NpgsqlConnectionStringBuilder(Admin) { Database = test._name }.ConnectionString;
        test.Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(test.ConnectionString).Options);
        if (migrate)
        {
            await test.Db.Database.MigrateAsync();
        }

        GitTestRepo.ConfigureGit();
        test.Context = new GitContext(test.Db, new RepositoryStore(test.Data), null, "http://localhost");
        return test;
    }

    /// <summary>A person with an account (their own address, a name in the addresses and a role).</summary>
    public async Task<User> AddUserAsync(string name, UserRole role = UserRole.User)
    {
        var user = await Accounts.CreateAsync(Db, $"{name.ToLowerInvariant()}@example.com", name.ToLowerInvariant(), name, new PasswordService().Hash("Start12345!"), role, null, CancellationToken.None);
        Db.ChangeTracker.Clear();
        return user;
    }

    /// <summary>The person as the business layer knows them.</summary>
    public async Task<Actor> ActorAsync(User user)
        => Actor.Of(await Db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id), await Accounts.UserNameAsync(Db, user.Id));

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        GitTestRepo.DeleteFolder(Data);
    }
}
