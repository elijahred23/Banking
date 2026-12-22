using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed partial class BankingDbContext
{
    public DbSet<AchDeskSetting> AchDeskSettings => Set<AchDeskSetting>();
    public DbSet<AchCompany> AchCompanies => Set<AchCompany>();
    public DbSet<AchControl> AchControls => Set<AchControl>();
    public DbSet<AchFlow> AchFlows => Set<AchFlow>();
    public DbSet<AchActivity> AchActivities => Set<AchActivity>();
    public DbSet<AchPlan> AchPlans => Set<AchPlan>();
    public DbSet<AchUpload> AchUploads => Set<AchUpload>();
    public DbSet<AchLink> AchLinks => Set<AchLink>();

    private static void ConfigureAchOperations(ModelBuilder model)
    {
        var desksetting = model.Entity<AchDeskSetting>();
        desksetting.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        desksetting.HasIndex(x => x.BankId).IsUnique();
        var company = model.Entity<AchCompany>();
        company.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        company.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        company.Property(x => x.DailyCredits).HasPrecision(19, 4);
        company.Property(x => x.DailyDebits).HasPrecision(19, 4);
        company.Property(x => x.PerEntry).HasPrecision(19, 4);
        company.Property(x => x.Rolling).HasPrecision(19, 4);
        company.Property(x => x.ReviewAbove).HasPrecision(19, 4);
        company.Property(x => x.Fee).HasPrecision(19, 4);
        company.HasIndex(x => new { x.BankId, x.CompanyId }).IsUnique();
        company.HasIndex(x => x.AccountId);
        var control = model.Entity<AchControl>();
        control.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        control.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        control.Property(x => x.Limit).HasPrecision(19, 4);
        control.HasIndex(x => new { x.BankId, x.CompanyId, x.Kind });
        control.HasIndex(x => x.AccountId);
        var flow = model.Entity<AchFlow>();
        flow.HasOne<AchEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        flow.Property(x => x.Fee).HasPrecision(19, 4);
        flow.HasIndex(x => x.EntryId).IsUnique();
        flow.HasIndex(x => new { x.Stage, x.SettlementDue });
        flow.HasIndex(x => x.GroupId);
        flow.HasIndex(x => x.ReturnGroupId);
        var activity = model.Entity<AchActivity>();
        activity.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        activity.HasOne<AchEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        activity.HasIndex(x => new { x.BankId, x.At });
        activity.HasIndex(x => x.EntryId);
        var plan = model.Entity<AchPlan>();
        plan.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        plan.HasOne<AchEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        plan.HasIndex(x => new { x.BankId, x.Active, x.NextDate });
        plan.HasIndex(x => x.EntryId);
        var upload = model.Entity<AchUpload>();
        upload.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        upload.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        upload.HasIndex(x => new { x.BankId, x.Reference }).IsUnique();
        upload.HasIndex(x => x.AccountId);
        var link = model.Entity<AchLink>();
        link.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<AchEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<AchEntry>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<AchUpload>().WithMany().HasForeignKey(x => x.UploadId).OnDelete(DeleteBehavior.Restrict);
        link.HasIndex(x => new { x.BankId, x.Kind });
        link.HasIndex(x => x.EntryId).IsUnique();
        link.HasIndex(x => x.SourceId);
        link.HasIndex(x => x.UploadId);
        model.Entity<AchLedgerEntry>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<AchLedgerEntry>().HasIndex(x => new { x.BankId, x.CreatedDate });
        model.Entity<AchFlow>().Property(x => x.Stage).IsConcurrencyToken();
    }
}
