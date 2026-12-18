using JobSeekerAutoSource.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace JobSeekerAutoSource.Infrastructure;

// Identity and app records use the same SQL Server database and migration.
public sealed class JobDbContext(DbContextOptions<JobDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<CandidateProfile> Profiles => Set<CandidateProfile>(); // Candidate table.
    public DbSet<JobPreference> Preferences => Set<JobPreference>(); // Preferences table.
    public DbSet<JobsScrapData> JobsScrapData => Set<JobsScrapData>(); // Operator-managed vacancy catalog.
    public DbSet<JobPosting> Jobs => Set<JobPosting>(); // Public job table.
    public DbSet<SenderAccount> SenderAccounts => Set<SenderAccount>(); // Private encrypted sender settings.
    public DbSet<ApplicationRecord> Applications => Set<ApplicationRecord>(); // Attempts table.

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model); // Retain Identity's keys and indexes.
        model.Entity<CandidateProfile>().HasKey(x => x.UserId); // One profile per account.
        model.Entity<JobPreference>().HasKey(x => x.UserId); // One preference per account.
        model.Entity<CandidateProfile>().HasOne<IdentityUser>().WithOne().HasForeignKey<CandidateProfile>(x => x.UserId); // Enforce ownership.
        model.Entity<JobPreference>().HasOne<IdentityUser>().WithOne().HasForeignKey<JobPreference>(x => x.UserId); // Enforce ownership.
        model.Entity<ApplicationRecord>().HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId); // Prevent orphan applications.
        model.Entity<SenderAccount>().HasKey(x => x.UserId); // One sender per candidate.
        model.Entity<SenderAccount>().HasOne<IdentityUser>().WithOne().HasForeignKey<SenderAccount>(x => x.UserId); // Enforce credential ownership.
        model.Entity<JobPosting>().HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict); // Protect private jobs and their history.
        model.Entity<JobPosting>().HasIndex(x => new { x.OwnerId, x.IsOpen }); // Efficient private job queue.
        model.Entity<JobsScrapData>().ToTable("JobsScrapData"); // Exact operator table name.
        model.Entity<JobsScrapData>().Property(v => v.Id).HasColumnName("id"); // Requested database column names.
        model.Entity<JobsScrapData>().Property(v => v.PostedDate).HasColumnName("posted_date").HasColumnType("date"); // Date-only comparisons are indexed.
        model.Entity<JobsScrapData>().Property(v => v.Text).HasColumnName("text").HasColumnType("nvarchar(max)"); // Raw Unicode post.
        model.Entity<JobsScrapData>().Property(v => v.Mail).HasColumnName("mail").HasMaxLength(255); // Single recruitment address.
        model.Entity<JobsScrapData>().HasIndex(v => v.PostedDate); // Efficient rolling window.
        model.Entity<JobPosting>().Property(v => v.Source).HasMaxLength(50); // Keep SQL Server composite index within its key limit.
        model.Entity<JobPosting>().Property(v => v.ExternalId).HasMaxLength(128); // Stable hash / identifier.
        model.Entity<JobPosting>().Property(v => v.MinimumYears).HasPrecision(6, 2); // Experience precision.
        model.Entity<CandidateProfile>().Property(v => v.YearsExperience).HasPrecision(6, 2); // Preserve fractional years.
        model.Entity<ApplicationRecord>().Property(v => v.RecipientRoleKey).HasMaxLength(64); // Hash of exact company, title and mailbox.
        model.Entity<ApplicationRecord>().HasIndex(v => new { v.UserId, v.Mode, v.RecipientRoleKey }).IsUnique().HasFilter("[RecipientRoleKey] IS NOT NULL"); // Prevent duplicate attempted roles across copied posts.
        model.Entity<JobPosting>().HasIndex(x => new { x.OwnerId, x.ScrapDataId, x.Mode }).IsUnique(); // Same catalog vacancy and candidate cannot send twice.
        model.Entity<ApplicationRecord>().HasIndex(x => new { x.UserId, x.SentUtc }); // Count actual accepted HR emails by local day.
        model.Entity<JobPosting>().HasIndex(x => new { x.Source, x.ExternalId }).IsUnique(); // Deduplicate imported jobs.
        model.Entity<JobPosting>().HasIndex(x => new { x.Source, x.IsOpen }); // Find open source jobs.
        model.Entity<ApplicationRecord>().HasIndex(x => new { x.UserId, x.JobPostingId }).IsUnique(); // Final duplicate protection.
        model.Entity<ApplicationRecord>().HasIndex(x => new { x.UserId, x.UpdatedUtc }); // Fast history listing.
        model.Entity<ApplicationRecord>().HasIndex(x => new { x.UserId, x.ReservedUtc }); // Fast daily reservations.
        model.Entity<ApplicationRecord>().HasIndex(x => x.Status); // Find interrupted and pending attempts.
        model.Entity<JobPreference>().ToTable(t => t.HasCheckConstraint("CK_Preferences_DailyLimit", "[DailyLimit] BETWEEN 1 AND 10")); // SQL Server rejects negative, zero and excessive limits.
        model.Entity<ApplicationRecord>().HasIndex(x => x.EmailStatus); // Find queued email notifications efficiently.
        model.Entity<JobPreference>().HasIndex(x => x.AutoApplyEnabled); // Find enabled candidates.
        model.Entity<ApplicationRecord>().HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobPostingId).OnDelete(DeleteBehavior.Restrict); // Preserve application history.
    }
}
