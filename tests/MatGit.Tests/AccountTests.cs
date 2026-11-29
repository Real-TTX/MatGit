using MatGit.Data;
using MatGit.Services;

namespace MatGit.Tests;

/// <summary>The business layer of the accounts: names in the addresses, only administrators manage accounts, the last administrator stays, a person changes only their own profile.</summary>
public sealed class AccountTests
{
    private static readonly UserCriteria All = new(null, null, null, "name", false, 1, 25);

    [DbFact]
    public async Task A_person_and_an_organization_share_the_names()
    {
        await using var t = await TestDatabase.CreateAsync();
        var passwords = new PasswordService();
        var (ada, error) = await Accounts.RegisterAsync(t.Db, passwords, "ada@example.com", "Ada", "Ada Lovelace", "Analytical-Engine-1");
        Assert.Null(error);
        Assert.Equal(UserRole.Admin, ada!.Role);

        var (_, taken) = await Accounts.RegisterAsync(t.Db, passwords, "bob@example.com", "ada", "Bob", "Difference-Engine-2");
        Assert.Equal("UserName", taken!.Field);
        var (_, reserved) = await Accounts.RegisterAsync(t.Db, passwords, "bob@example.com", "admin", "Bob", "Difference-Engine-2");
        Assert.Equal("UserName", reserved!.Field);

        var actor = await t.ActorAsync(ada);
        var (org, errors, _) = await Organizations.SaveAsync(t.Db, actor, null, new OrganizationInput("ADA", string.Empty, string.Empty, string.Empty, string.Empty, OwnerVisibility.Public));
        Assert.Null(org);
        Assert.Contains(errors, e => e.Field == nameof(OrganizationInput.Name));

        var signedIn = await Accounts.SignInAsync(t.Db, passwords, "Ada", "Analytical-Engine-1");
        Assert.NotNull(signedIn.User);
        Assert.Null((await Accounts.SignInAsync(t.Db, passwords, "ada@example.com", "wrong-password")).User);
    }

    [DbFact]
    public async Task Only_an_administrator_lists_and_reads_accounts()
    {
        await using var t = await TestDatabase.CreateAsync();
        var admin = await t.AddUserAsync("Ada", UserRole.Admin);
        var bob = await t.AddUserAsync("Bob");

        Assert.Null(await UserAdmin.ListAsync(t.Db, bob.Id, All));
        Assert.Null(await UserAdmin.GetAsync(t.Db, bob.Id, admin.Id));

        var list = await UserAdmin.ListAsync(t.Db, admin.Id, All);
        Assert.NotNull(list);
        Assert.Equal(2, list.Total);
        Assert.Equal("ada", (await UserAdmin.GetAsync(t.Db, admin.Id, admin.Id))!.UserName);
    }

    [DbFact]
    public async Task A_person_cannot_change_or_delete_other_accounts()
    {
        await using var t = await TestDatabase.CreateAsync();
        var admin = await t.AddUserAsync("Ada", UserRole.Admin);
        var bob = await t.AddUserAsync("Bob");

        var saved = await UserAdmin.UpdateAsync(t.Db, new PasswordService(), bob.Id, admin.Id, new UserInput("ada", "Hacked", "ada@example.com", UserRole.User, false, string.Empty));
        Assert.True(saved.Denied);
        Assert.Equal(UserDeleted.Denied, await UserAdmin.DeleteAsync(t.Context, null!, bob.Id, admin.Id));

        t.Db.ChangeTracker.Clear();
        Assert.Equal("Ada", (await UserAdmin.GetAsync(t.Db, admin.Id, admin.Id))!.DisplayName);
    }

    [DbFact]
    public async Task The_last_administrator_keeps_the_role()
    {
        await using var t = await TestDatabase.CreateAsync();
        var admin = await t.AddUserAsync("Ada", UserRole.Admin);

        var saved = await UserAdmin.UpdateAsync(t.Db, new PasswordService(), admin.Id, admin.Id, new UserInput("ada", "Ada", "ada@example.com", UserRole.User, true, string.Empty));
        Assert.Contains(saved.Errors, e => e.Field == nameof(UserInput.Role));
        Assert.Equal(UserDeleted.CannotDelete, await UserAdmin.DeleteAsync(t.Context, null!, admin.Id, admin.Id));
    }

    [DbFact]
    public async Task The_profile_is_checked_and_renames_the_owner()
    {
        await using var t = await TestDatabase.CreateAsync();
        var bob = await t.AddUserAsync("Bob");
        await t.AddUserAsync("Carol");

        var (saved, errors) = await Profiles.UpdateAsync(t.Db, bob.Id, new ProfileInput("carol", " ", string.Empty, "nope", string.Empty, string.Empty, "Nowhere/City", "standard", true));
        Assert.False(saved);
        Assert.Equal(["UserName", "DisplayName", "TimeZone", "Website"], errors.Select(e => e.Field));

        (saved, _) = await Profiles.UpdateAsync(t.Db, bob.Id, new ProfileInput("robert", " Robert ", "Engines", "https://example.com", "London", "de", "Europe/Berlin", "oled", false));
        Assert.True(saved);
        var profile = await Profiles.GetAsync(t.Db, bob.Id);
        Assert.Equal(("robert", "Robert", "oled", false), (profile!.UserName, profile.DisplayName, profile.Scheme, profile.EmailNotifications));
        Assert.NotNull(await Owners.FindAsync(t.Db, Actor.Anonymous, "robert"));
        Assert.Null(await Owners.FindAsync(t.Db, Actor.Anonymous, "bob"));
        Assert.False(await Profiles.SetThemeAsync(t.Db, bob.Id, "pink"));
    }
}
