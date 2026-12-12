using MatGit.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MatGit.Data;

/// <summary>
/// The database (PostgreSQL). Tables are PascalCase and singular, the key is always <c>Id</c> (BIGINT), every record has CreateDate, CreateUserId, UpdateDate and UpdateUserId
/// (filled in <see cref="SaveChangesAsync(bool, CancellationToken)"/>), and a record with an <c>UpdateState</c> is deleted softly (0 = deleted, 1 = created, 2 = updated).
/// The code itself is not in the database: every repository is a bare Git repository in the volume (<c>Services/Git/RepositoryStore</c>).
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, CurrentUser? current = null) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<UserSession> Sessions => Set<UserSession>();

    public DbSet<Owner> Owners => Set<Owner>();

    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();

    public DbSet<Repository> Repositories => Set<Repository>();

    public DbSet<Collaborator> Collaborators => Set<Collaborator>();

    public DbSet<Star> Stars => Set<Star>();

    public DbSet<Issue> Issues => Set<Issue>();

    public DbSet<PullRequest> PullRequests => Set<PullRequest>();

    public DbSet<IssueComment> IssueComments => Set<IssueComment>();

    public DbSet<Label> Labels => Set<Label>();

    public DbSet<IssueLabel> IssueLabels => Set<IssueLabel>();

    public DbSet<AccessToken> AccessTokens => Set<AccessToken>();

    public DbSet<Webhook> Webhooks => Set<Webhook>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<SshKey> SshKeys => Set<SshKey>();

    public DbSet<Activity> Activities => Set<Activity>();

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    public DbSet<CommitStatus> CommitStatuses => Set<CommitStatus>();

    public DbSet<BranchRule> BranchRules => Set<BranchRule>();

    public DbSet<CheckSource> CheckSources => Set<CheckSource>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.ToTable("User");
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.OwnerId).IsUnique();
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Language).HasMaxLength(5);
            e.Property(x => x.Theme).HasMaxLength(10);
            e.Property(x => x.Scheme).HasMaxLength(10);
            e.Property(x => x.ExternalSubject).HasMaxLength(200);
            e.HasIndex(x => x.ExternalSubject).IsUnique().HasFilter("\"ExternalSubject\" IS NOT NULL");
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<UserSession>(e =>
        {
            e.ToTable("UserSession");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.Property(x => x.IdentitySessionId).HasMaxLength(200);
            e.HasIndex(x => x.IdentitySessionId);
        });

        b.Entity<Owner>(e =>
        {
            e.ToTable("Owner");
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.LowerName).HasMaxLength(40);
            e.HasIndex(x => x.LowerName).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Website).HasMaxLength(300);
            e.Property(x => x.Location).HasMaxLength(120);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<OrganizationMember>(e =>
        {
            e.ToTable("OrganizationMember");
            e.HasIndex(x => new { x.OrganizationId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Repository>(e =>
        {
            e.ToTable("Repository");
            e.HasIndex(x => new { x.OwnerId, x.LowerName }).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.HasIndex(x => x.ForkOfId);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ForkOf).WithMany().HasForeignKey(x => x.ForkOfId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.LowerName).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Website).HasMaxLength(300);
            e.Property(x => x.DefaultBranch).HasMaxLength(255);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<Collaborator>(e =>
        {
            e.ToTable("Collaborator");
            e.HasIndex(x => new { x.RepositoryId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Star>(e =>
        {
            e.ToTable("Star");
            e.HasIndex(x => new { x.RepositoryId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Issue>(e =>
        {
            e.ToTable("Issue");
            e.HasIndex(x => new { x.RepositoryId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.RepositoryId, x.IsPull, x.IsClosed });
            e.HasIndex(x => x.AuthorId);
            e.HasIndex(x => x.AssigneeId);
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Assignee).WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Pull).WithOne(x => x.Issue).HasForeignKey<PullRequest>(x => x.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Title).HasMaxLength(255);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<PullRequest>(e =>
        {
            e.ToTable("PullRequest");
            e.HasIndex(x => x.IssueId).IsUnique();
            e.HasIndex(x => new { x.HeadRepositoryId, x.HeadBranch });
            e.HasOne(x => x.HeadRepository).WithMany().HasForeignKey(x => x.HeadRepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.HeadBranch).HasMaxLength(255);
            e.Property(x => x.BaseBranch).HasMaxLength(255);
            e.Property(x => x.HeadCommit).HasMaxLength(64);
            e.Property(x => x.MergeCommit).HasMaxLength(64);
            e.Property(x => x.MergeBase).HasMaxLength(64);
        });

        b.Entity<IssueComment>(e =>
        {
            e.ToTable("IssueComment");
            e.HasIndex(x => x.IssueId);
            e.HasOne(x => x.Issue).WithMany().HasForeignKey(x => x.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<Label>(e =>
        {
            e.ToTable("Label");
            e.HasIndex(x => x.RepositoryId);
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Colour).HasMaxLength(7);
            e.Property(x => x.Description).HasMaxLength(200);
        });

        b.Entity<IssueLabel>(e =>
        {
            e.ToTable("IssueLabel");
            e.HasIndex(x => new { x.IssueId, x.LabelId }).IsUnique();
            e.HasIndex(x => x.LabelId);
            e.HasOne(x => x.Issue).WithMany(x => x.Labels).HasForeignKey(x => x.IssueId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Label).WithMany().HasForeignKey(x => x.LabelId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AccessToken>(e =>
        {
            e.ToTable("AccessToken");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.SecretHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.SecretHash).HasMaxLength(64);
            e.Property(x => x.SecretPrefix).HasMaxLength(16);
        });

        b.Entity<Webhook>(e =>
        {
            e.ToTable("Webhook");
            e.HasIndex(x => x.RepositoryId);
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.SecretProtected).HasMaxLength(1000);
        });

        b.Entity<WebhookDelivery>(e =>
        {
            e.ToTable("WebhookDelivery");
            e.HasIndex(x => x.DeliveryId).IsUnique();
            e.HasIndex(x => new { x.WebhookId, x.CreateDate });
            e.HasIndex(x => new { x.State, x.CreateDate });
            e.HasIndex(x => x.CreateDate);
            e.HasOne(x => x.Webhook).WithMany().HasForeignKey(x => x.WebhookId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Event).HasMaxLength(30);
            e.Property(x => x.Action).HasMaxLength(30);
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.Error).HasMaxLength(500);
        });

        b.Entity<SshKey>(e =>
        {
            e.ToTable("SshKey");
            e.HasIndex(x => x.Fingerprint).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.KeyType).HasMaxLength(64);
            e.Property(x => x.PublicKey).HasMaxLength(8192);
            e.Property(x => x.Fingerprint).HasMaxLength(64);
        });

        b.Entity<Activity>(e =>
        {
            e.ToTable("Activity");
            e.HasIndex(x => x.OccurredDate);
            e.HasIndex(x => new { x.RepositoryId, x.OccurredDate });
            e.HasIndex(x => new { x.UserId, x.OccurredDate });
            e.Property(x => x.Consumer).HasMaxLength(64);
            e.Property(x => x.Action).HasMaxLength(30);
            e.Property(x => x.Target).HasMaxLength(255);
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.Property(x => x.Url).HasMaxLength(500);
        });

        b.Entity<SystemSetting>(e =>
        {
            e.ToTable("SystemSetting");
            e.Property(x => x.PublicUrl).HasMaxLength(300);
            e.Property(x => x.SeenUrl).HasMaxLength(300);
            e.Property(x => x.DefaultBranch).HasMaxLength(100);
            e.Property(x => x.WebhookHosts).HasMaxLength(2000);
        });

        b.Entity<CommitStatus>(e =>
        {
            e.ToTable("CommitStatus");
            e.HasIndex(x => new { x.RepositoryId, x.CommitId, x.Context, x.Id });
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Creator).WithMany().HasForeignKey(x => x.CreatorId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.CommitId).HasMaxLength(64);
            e.Property(x => x.Context).HasMaxLength(255);
            e.Property(x => x.TargetUrl).HasMaxLength(500);
            e.Property(x => x.Description).HasMaxLength(500);
        });

        b.Entity<BranchRule>(e =>
        {
            e.ToTable("BranchRule");
            e.HasIndex(x => new { x.RepositoryId, x.Pattern }).IsUnique();
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Pattern).HasMaxLength(200);
            e.Property(x => x.RequiredChecks).HasMaxLength(2000);
        });

        b.Entity<CheckSource>(e =>
        {
            e.ToTable("CheckSource");
            e.HasIndex(x => x.SecretHash).IsUnique();
            e.HasIndex(x => new { x.RepositoryId, x.Name }).IsUnique();
            e.HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Contexts).HasMaxLength(2000);
            e.Property(x => x.SecretHash).HasMaxLength(64);
            e.Property(x => x.SecretPrefix).HasMaxLength(16);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Stamp();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Stamp();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Fills the audit columns, and turns the delete of a soft record into UpdateState 0.</summary>
    private void Stamp()
    {
        var now = DateTime.UtcNow;
        var user = current?.Id;
        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            var entity = entry.Entity;
            if (entry.State == EntityState.Deleted && entity is SoftEntity soft)
            {
                entry.State = EntityState.Modified;
                soft.UpdateState = SoftEntity.Deleted;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (entity.CreateDate == default)
                    {
                        entity.CreateDate = now;
                    }

                    entity.CreateUserId ??= user;
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.CreateUserId;
                    break;
                case EntityState.Modified:
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.UpdateUserId;
                    if (entity is SoftEntity { UpdateState: not SoftEntity.Deleted } updated)
                    {
                        updated.UpdateState = SoftEntity.Updated;
                    }

                    break;
            }
        }
    }
}

/// <summary>For <c>dotnet ef migrations add</c>: no database is needed to create a migration.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=matgit;Username=matgit;Password=matgit").Options);
}
