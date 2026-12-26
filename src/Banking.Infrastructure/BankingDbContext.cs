using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed partial class BankingDbContext(DbContextOptions<BankingDbContext> options) : DbContext(options)
{
    public DbSet<CorrespondentAuthorizationEvent> CorrespondentAuthorizationEvents => Set<CorrespondentAuthorizationEvent>();
    public DbSet<CorrespondentServiceAgreement> CorrespondentServiceAgreements => Set<CorrespondentServiceAgreement>();
    public DbSet<CorrespondentBookOrder> CorrespondentBookOrders => Set<CorrespondentBookOrder>();
    public DbSet<CorrespondentFundingRule> CorrespondentFundingRules => Set<CorrespondentFundingRule>();
    public DbSet<CorrespondentFundingRun> CorrespondentFundingRuns => Set<CorrespondentFundingRun>();
    public DbSet<CorrespondentAccount> CorrespondentAccounts => Set<CorrespondentAccount>();
    public DbSet<CorrespondentPaymentLink> CorrespondentPaymentLinks => Set<CorrespondentPaymentLink>();
    public DbSet<CorrespondentLedgerEntry> CorrespondentLedgerEntries => Set<CorrespondentLedgerEntry>();
    public DbSet<AccountStatement> AccountStatements => Set<AccountStatement>();
    public DbSet<AccountStatementEntry> AccountStatementEntries => Set<AccountStatementEntry>();
    public DbSet<StatementSchedule> StatementSchedules => Set<StatementSchedule>();
    public DbSet<StatementDelivery> StatementDeliveries => Set<StatementDelivery>();
    public DbSet<StatementReconciliation> StatementReconciliations => Set<StatementReconciliation>();
    public DbSet<FedFundsTrade> FedFundsTrades => Set<FedFundsTrade>();
    public DbSet<FedFundsQuote> FedFundsQuotes => Set<FedFundsQuote>();
    public DbSet<FedFundsCreditLine> FedFundsCreditLines => Set<FedFundsCreditLine>();
    public DbSet<FedFundsApproval> FedFundsApprovals => Set<FedFundsApproval>();
    public DbSet<FedFundsAccrual> FedFundsAccruals => Set<FedFundsAccrual>();
    public DbSet<FedFundsPaymentObligation> FedFundsPaymentObligations => Set<FedFundsPaymentObligation>();
    public DbSet<FedFundsEvent> FedFundsEvents => Set<FedFundsEvent>();
    public DbSet<BankReportTask> BankReportTasks => Set<BankReportTask>();
    public DbSet<BankReportRun> BankReportRuns => Set<BankReportRun>();
    public DbSet<StudioScenario> StudioScenarios => Set<StudioScenario>();
    public DbSet<StudioCampaign> StudioCampaigns => Set<StudioCampaign>();
    public DbSet<StudioDebitAuthorization> StudioDebitAuthorizations => Set<StudioDebitAuthorization>();
    public DbSet<StudioAchRepair> StudioAchRepairs => Set<StudioAchRepair>();
    public DbSet<StudioNote> StudioNotes => Set<StudioNote>();
    public DbSet<StudioFundingRequest> StudioFundingRequests => Set<StudioFundingRequest>();
    public DbSet<StudioDay> StudioDays => Set<StudioDay>();
    public DbSet<StudioSettings> StudioSettings => Set<StudioSettings>();
    public DbSet<PayrollMember> PayrollMembers => Set<PayrollMember>();
    public DbSet<BalanceReceipt> BalanceReceipts => Set<BalanceReceipt>();
    public DbSet<Bank> Banks => Set<Bank>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<WireTransfer> WireTransfers => Set<WireTransfer>();
    public DbSet<IsoMessage> IsoMessages => Set<IsoMessage>();
    public DbSet<MessageExchange> MessageExchanges => Set<MessageExchange>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ConsumerInboxMessage> ConsumerInboxMessages => Set<ConsumerInboxMessage>();
    public DbSet<DeadLetterMessage> DeadLetterMessages => Set<DeadLetterMessage>();
    public DbSet<WireEvent> WireEvents => Set<WireEvent>();
    public DbSet<WireCase> WireCases => Set<WireCase>();
    public DbSet<MessageDelivery> MessageDeliveries => Set<MessageDelivery>();
    public DbSet<FedSettlement> FedSettlements => Set<FedSettlement>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<CorrespondentRelationship> CorrespondentRelationships => Set<CorrespondentRelationship>();
    public DbSet<PaymentRoute> PaymentRoutes => Set<PaymentRoute>();
    public DbSet<PaymentRouteStep> PaymentRouteSteps => Set<PaymentRouteStep>();
    public DbSet<AchFile> AchFiles => Set<AchFile>();
    public DbSet<AchBatch> AchBatches => Set<AchBatch>();
    public DbSet<AchEntry> AchEntries => Set<AchEntry>();
    public DbSet<AchReturn> AchReturns => Set<AchReturn>();
    public DbSet<AchNotificationOfChange> AchNotificationsOfChange => Set<AchNotificationOfChange>();
    public DbSet<AchLedgerEntry> AchLedgerEntries => Set<AchLedgerEntry>();
    public DbSet<CheckDeposit> CheckDeposits => Set<CheckDeposit>();
    public DbSet<CheckImage> CheckImages => Set<CheckImage>();
    public DbSet<CheckCashLetter> CheckCashLetters => Set<CheckCashLetter>();
    public DbSet<CheckReturn> CheckReturns => Set<CheckReturn>();
    public DbSet<CheckLedgerEntry> CheckLedgerEntries => Set<CheckLedgerEntry>();
    public DbSet<CheckEvent> CheckEvents => Set<CheckEvent>();
    public DbSet<LearningProgress> LearningProgress => Set<LearningProgress>();
    public DbSet<LearningAttempt> LearningAttempts => Set<LearningAttempt>();
    public DbSet<LearningRun> LearningRuns => Set<LearningRun>();
    public DbSet<LearningAssignment> LearningAssignments => Set<LearningAssignment>();
    public DbSet<SimulationState> SimulationStates => Set<SimulationState>();
    public DbSet<OperationsCase> OperationsCases => Set<OperationsCase>();

    public DbSet<ReserveJournal> ReserveJournals => Set<ReserveJournal>();
    public DbSet<ReserveMandate> ReserveMandates => Set<ReserveMandate>();

    private void ValidateImmutableRecords()
    {
        ChangeTracker.DetectChanges();
        foreach (var journal in ChangeTracker.Entries<CorrespondentLedgerEntry>()
            .Where(x => x.State == EntityState.Added).Select(x => x.Entity).GroupBy(x => x.JournalId))
            CorrespondentPositionPolicy.RequireJournal(journal.ToList());
        if (ChangeTracker.Entries().Any(x => x.State is EntityState.Modified or EntityState.Deleted
            && x.Entity is ReserveJournal or ReserveMandate or AccountStatement or AccountStatementEntry or CorrespondentLedgerEntry or CorrespondentAuthorizationEvent or CorrespondentFundingRun))
            throw new InvalidOperationException("Reserve records, statement snapshots and posted correspondent journals are immutable; publish a correction or append a new posting.");
    }
    public override int SaveChanges() { ValidateImmutableRecords(); return base.SaveChanges(); }
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { ValidateImmutableRecords(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    { ValidateImmutableRecords(); return base.SaveChangesAsync(cancellationToken); }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    { ValidateImmutableRecords(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LabProfile>().ToTable("LabProfiles").HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LabProfile>().HasIndex(x => new { x.State, x.Due });
        modelBuilder.Entity<LabDecision>().ToTable("LabDecisions").HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<LabDecision>().HasIndex(x => new { x.BankId, x.Key }).IsUnique();
        modelBuilder.Entity<LabDecision>().HasIndex(x => new { x.BankId, x.At });
        modelBuilder.Entity<LabDecision>().HasIndex(x => new { x.Correlation });
        modelBuilder.Entity<LabDecision>().HasIndex(x => new { x.ItemId });
        modelBuilder.Entity<LabProfile>().Property(x => x.Revision).IsConcurrencyToken();
        var reserve = modelBuilder.Entity<ReserveJournal>();
        reserve.ToTable(t => t.HasCheckConstraint("CK_ReserveJournal", "Amount > 0 AND DebitBankId <> CreditBankId"));
        reserve.Property(x => x.Rail).HasConversion<string>().HasMaxLength(24);
        reserve.Property(x => x.Amount).HasPrecision(19, 4);
        reserve.Property(x => x.DebitClosing).HasPrecision(19, 4);
        reserve.Property(x => x.CreditClosing).HasPrecision(19, 4);
        reserve.HasIndex(x => new { x.PaymentKey, x.Rail, x.Movement }).IsUnique();
        reserve.HasIndex(x => new { x.DebitBankId, x.PostedUtc });
        reserve.HasIndex(x => new { x.CreditBankId, x.PostedUtc });
        reserve.HasOne<Bank>().WithMany().HasForeignKey(x => x.DebitBankId).OnDelete(DeleteBehavior.Restrict);
        reserve.HasOne<Bank>().WithMany().HasForeignKey(x => x.CreditBankId).OnDelete(DeleteBehavior.Restrict);
        var mandate = modelBuilder.Entity<ReserveMandate>();
        mandate.HasIndex(x => new { x.BankId, x.CreatedUtc });
        mandate.Property(x => x.PreviousLimit).HasPrecision(19, 4);
        mandate.Property(x => x.CreditLimit).HasPrecision(19, 4);
        mandate.HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        ConfigureAchOperations(modelBuilder);
        FedFundsModelConfiguration.Configure(modelBuilder);
        StatementModelConfiguration.Configure(modelBuilder);
        CorrespondentPlatformConfiguration.Configure(modelBuilder);
        modelBuilder.Entity<BankReportTask>().Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<BankReportTask>().Property(x => x.Frequency).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<BankReportTask>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankReportTask>().HasIndex(x => new { x.BankId, x.CreatedAt });
        modelBuilder.Entity<BankReportTask>().HasIndex(x => new { x.Enabled, x.NextRunAt });
        modelBuilder.Entity<BankReportRun>().Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<BankReportRun>().Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<BankReportRun>().Property(x => x.LeaseToken).IsConcurrencyToken();
        modelBuilder.Entity<BankReportRun>().HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankReportRun>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BankReportRun>().HasIndex(x => x.TaskId).IsUnique().HasFilter("[CompletedAt] IS NULL");
        modelBuilder.Entity<BankReportRun>().HasIndex(x => new { x.BankId, x.RequestedAt });
        modelBuilder.Entity<BankReportRun>().HasIndex(x => new { x.Status, x.LeaseUntil, x.RequestedAt });
        modelBuilder.Entity<Bank>().Property(x => x.MasterAccountBalance).HasPrecision(19, 4).IsConcurrencyToken();
        modelBuilder.Entity<Bank>().Property(x => x.FedwireCreditLimit).HasPrecision(19, 4);
        modelBuilder.Entity<Bank>().Property(x => x.AchExposureLimit).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.Balance).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.HeldBalance).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.PendingCreditBalance).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.ProvisionalCreditBalance).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.UncollectedBalance).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.OverdraftLimit).HasPrecision(19, 4);
        modelBuilder.Entity<Account>().Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<Account>().Property(x => x.Balance).IsConcurrencyToken();
        modelBuilder.Entity<Account>().Property(x => x.HeldBalance).IsConcurrencyToken();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Amount).HasPrecision(19, 4);
        modelBuilder.Entity<Bank>().HasIndex(x => x.RoutingNumber).IsUnique();
        modelBuilder.Entity<Bank>().HasIndex(x => x.FedParticipantId).IsUnique();
        modelBuilder.Entity<Bank>().HasIndex(x => x.Bic).IsUnique();
        modelBuilder.Entity<Account>().HasIndex(x => x.AccountNumber).IsUnique();
        modelBuilder.Entity<WireTransfer>().HasIndex(x => x.CorrelationId);
        modelBuilder.Entity<WireTransfer>().HasIndex(x => new { x.BankId, x.CorrelationId })
            .HasDatabaseName("UX_WireTransfers_IncomingSettlement").IsUnique()
            .HasFilter("[Direction] = N'Incoming'");
        modelBuilder.Entity<WireTransfer>().HasIndex(x => new { x.BankId, x.CustomerReference })
            .IsUnique().HasFilter("[CustomerReference] IS NOT NULL");
        modelBuilder.Entity<FedSettlement>().HasIndex(x => x.CorrelationId).IsUnique();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Direction).HasConversion<string>();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Status).IsConcurrencyToken();
        modelBuilder.Entity<IsoMessage>().Property(x => x.Direction).HasConversion<string>();
        modelBuilder.Entity<IsoMessage>().HasOne(x => x.WireTransfer).WithMany(x => x.IsoMessages)
            .HasForeignKey(x => x.WireTransferId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<IsoMessage>().HasOne(x => x.MessageExchange).WithMany(x => x.Messages)
            .HasForeignKey(x => x.MessageExchangeId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MessageExchange>().Property(x => x.Type).HasConversion<string>();
        modelBuilder.Entity<MessageExchange>().Property(x => x.Status).HasConversion<string>()
            .IsConcurrencyToken();
        modelBuilder.Entity<MessageExchange>().Property(x => x.Rail).HasConversion<string>();
        modelBuilder.Entity<MessageExchange>().Property(x => x.Amount).HasPrecision(19, 4);
        modelBuilder.Entity<MessageExchange>().HasIndex(x => new { x.BankId, x.CreatedDate });
        modelBuilder.Entity<MessageExchange>().HasOne(x => x.Bank).WithMany()
            .HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MessageExchange>().HasOne(x => x.CounterpartyBank).WithMany()
            .HasForeignKey(x => x.CounterpartyBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OutboxMessage>().HasIndex(x => new { x.PublishedDate, x.NextAttemptDate });
        modelBuilder.Entity<OutboxMessage>().HasIndex(x => new { x.BankId, x.PublishedDate });
        modelBuilder.Entity<OutboxMessage>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ConsumerInboxMessage>().HasIndex(x => new { x.Queue, x.MessageId }).IsUnique();
        modelBuilder.Entity<ConsumerInboxMessage>().HasIndex(x => new { x.BankId, x.CompletedDate });
        modelBuilder.Entity<ConsumerInboxMessage>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<DeadLetterMessage>().Property(x => x.ReplayedDate).IsConcurrencyToken();
        modelBuilder.Entity<DeadLetterMessage>().HasIndex(x => new { x.BankId, x.ReplayedDate, x.FailedDate });
        modelBuilder.Entity<DeadLetterMessage>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<DeadLetterMessage>().HasOne<ConsumerInboxMessage>().WithMany()
            .HasForeignKey(x => x.ConsumerInboxMessageId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MessageDelivery>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Scenario).HasConversion<string>();
        modelBuilder.Entity<WireTransfer>().Property(x => x.Rail).HasConversion<string>();
        modelBuilder.Entity<WireTransfer>().Property(x => x.TransferType).HasConversion<string>();
        modelBuilder.Entity<WireCase>().Property(x => x.Type).HasConversion<string>();
        modelBuilder.Entity<WireCase>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<WireCase>().HasIndex(x => new { x.WireTransferId, x.CreatedDate });
        modelBuilder.Entity<WireCase>().HasOne(x => x.WireTransfer).WithMany(x => x.Cases)
            .HasForeignKey(x => x.WireTransferId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WireCase>().HasOne<Bank>().WithMany()
            .HasForeignKey(x => x.RequestedByBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LedgerEntry>().Property(x => x.Debit).HasPrecision(19, 4);
        modelBuilder.Entity<LedgerEntry>().Property(x => x.Credit).HasPrecision(19, 4);
        modelBuilder.Entity<LedgerEntry>().HasIndex(x => x.WireTransferId);
        modelBuilder.Entity<LedgerEntry>().HasIndex(x => x.JournalId);
        modelBuilder.Entity<WireTransfer>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CorrespondentRelationship>().HasIndex(x => new
            { x.FromBankId, x.ToBankId, x.CurrencyCode, x.Rail }).IsUnique();
        modelBuilder.Entity<CorrespondentRelationship>().HasOne(x => x.FromBank).WithMany()
            .HasForeignKey(x => x.FromBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CorrespondentRelationship>().HasOne(x => x.ToBank).WithMany()
            .HasForeignKey(x => x.ToBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentRoute>().HasIndex(x => x.PaymentId).IsUnique();
        modelBuilder.Entity<PaymentRoute>().HasOne(x => x.Payment).WithOne(x => x.PaymentRoute)
            .HasForeignKey<PaymentRoute>(x => x.PaymentId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<PaymentRoute>().HasOne(x => x.OriginBank).WithMany()
            .HasForeignKey(x => x.OriginBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentRoute>().HasOne(x => x.DestinationBank).WithMany()
            .HasForeignKey(x => x.DestinationBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentRouteStep>().HasIndex(x => new { x.PaymentRouteId, x.StepNumber }).IsUnique();
        modelBuilder.Entity<PaymentRouteStep>().HasIndex(x => x.MessageId)
            .HasFilter("[MessageId] IS NOT NULL");
        modelBuilder.Entity<PaymentRouteStep>().HasOne(x => x.PaymentRoute).WithMany(x => x.Steps)
            .HasForeignKey(x => x.PaymentRouteId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<PaymentRouteStep>().HasOne(x => x.FromBank).WithMany()
            .HasForeignKey(x => x.FromBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PaymentRouteStep>().HasOne(x => x.ToBank).WithMany()
            .HasForeignKey(x => x.ToBankId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AchEntry>().Property(x => x.Amount).HasPrecision(19, 4);
        modelBuilder.Entity<AchEntry>().Property(x => x.SecCode).HasConversion<string>();
        modelBuilder.Entity<AchEntry>().Property(x => x.TransactionCode).HasConversion<string>();
        modelBuilder.Entity<AchEntry>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<AchEntry>().Property(x => x.Purpose).HasConversion<string>();
        modelBuilder.Entity<AchEntry>().Property(x => x.Scenario).HasConversion<string>();
        modelBuilder.Entity<AchBatch>().Property(x => x.SecCode).HasConversion<string>();
        modelBuilder.Entity<AchEntry>().HasIndex(x => x.TraceNumber);
        modelBuilder.Entity<AchEntry>().HasIndex(x => x.ReceivingRoutingNumber);
        modelBuilder.Entity<AchBatch>().HasIndex(x => x.EffectiveEntryDate);
        modelBuilder.Entity<AchFile>().HasIndex(x => x.CreatedDate);
        modelBuilder.Entity<AchEntry>().HasOne(x => x.OriginatingBank).WithMany()
            .HasForeignKey(x => x.OriginatingBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AchEntry>().HasOne(x => x.ReceivingBank).WithMany()
            .HasForeignKey(x => x.ReceivingBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AchEntry>().HasOne(x => x.OriginatingAccount).WithMany()
            .HasForeignKey(x => x.OriginatingAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AchBatch>().HasOne(x => x.OriginatingBank).WithMany()
            .HasForeignKey(x => x.OriginatingBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AchFile>().HasOne(x => x.OriginatingBank).WithMany()
            .HasForeignKey(x => x.OriginatingBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AchLedgerEntry>().Property(x => x.Debit).HasPrecision(19, 4);
        modelBuilder.Entity<AchLedgerEntry>().Property(x => x.Credit).HasPrecision(19, 4);
        modelBuilder.Entity<AchLedgerEntry>().HasIndex(x => x.AchEntryId);
        modelBuilder.Entity<AchLedgerEntry>().HasIndex(x => x.JournalId);

        modelBuilder.Entity<CheckDeposit>().Property(x => x.Amount).HasPrecision(19, 4);
        modelBuilder.Entity<CheckDeposit>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<CheckDeposit>().Property(x => x.Scenario).HasConversion<string>();
        modelBuilder.Entity<CheckImage>().Property(x => x.Side).HasConversion<string>().HasMaxLength(10);
        modelBuilder.Entity<CheckImage>().Property(x => x.Format).HasConversion<string>().HasMaxLength(10);
        modelBuilder.Entity<CheckDeposit>().HasIndex(x => x.CorrelationId).IsUnique();
        modelBuilder.Entity<CheckDeposit>().HasIndex(x => x.PayingRoutingNumber);
        modelBuilder.Entity<CheckDeposit>().HasIndex(x => new
            { x.PayingRoutingNumber, x.PayingAccountNumber, x.CheckNumber, x.Amount });
        modelBuilder.Entity<CheckImage>().HasIndex(x => new { x.CheckDepositId, x.Side }).IsUnique();
        modelBuilder.Entity<CheckCashLetter>().HasIndex(x => x.CreatedDate);
        modelBuilder.Entity<CheckReturn>().HasIndex(x => x.CheckDepositId);
        modelBuilder.Entity<CheckLedgerEntry>().Property(x => x.Debit).HasPrecision(19, 4);
        modelBuilder.Entity<CheckLedgerEntry>().Property(x => x.Credit).HasPrecision(19, 4);
        modelBuilder.Entity<CheckLedgerEntry>().HasIndex(x => x.CheckDepositId);
        modelBuilder.Entity<CheckLedgerEntry>().HasIndex(x => x.JournalId);
        // Workers append events with application-assigned IDs to already tracked deposits.
        modelBuilder.Entity<CheckEvent>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<CheckEvent>().HasIndex(x => x.CheckDepositId);
        modelBuilder.Entity<CheckDeposit>().HasOne(x => x.DepositoryBank).WithMany()
            .HasForeignKey(x => x.DepositoryBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CheckDeposit>().HasOne(x => x.PayingBank).WithMany()
            .HasForeignKey(x => x.PayingBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CheckDeposit>().HasOne(x => x.DepositingAccount).WithMany()
            .HasForeignKey(x => x.DepositingAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CheckDeposit>().HasOne(x => x.CashLetter).WithMany(x => x.Deposits)
            .HasForeignKey(x => x.CheckCashLetterId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CheckCashLetter>().HasOne(x => x.DepositoryBank).WithMany()
            .HasForeignKey(x => x.DepositoryBankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LearningProgress>().HasIndex(x => new { x.BankId, x.LearnerAlias, x.MissionId }).IsUnique();
        modelBuilder.Entity<LearningProgress>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LearningAttempt>().HasIndex(x => new { x.BankId, x.MissionId, x.CreatedDate });
        modelBuilder.Entity<LearningAttempt>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LearningRun>().Property(x => x.BaselineCustomerBalance).HasPrecision(19, 4);
        modelBuilder.Entity<LearningRun>().Property(x => x.BaselineHeldBalance).HasPrecision(19, 4);
        modelBuilder.Entity<LearningRun>().Property(x => x.BaselineMasterBalance).HasPrecision(19, 4);
        modelBuilder.Entity<LearningRun>().HasIndex(x => new { x.BankId, x.MissionId, x.StartedDate });
        modelBuilder.Entity<LearningRun>().HasIndex(x => new { x.BankId, x.ItemType, x.ItemId });
        modelBuilder.Entity<LearningRun>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LearningAssignment>().HasIndex(x => new { x.BankId, x.Cohort, x.MissionId, x.IsActive });
        modelBuilder.Entity<LearningAssignment>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SimulationState>().Property(x => x.SpeedMultiplier).HasPrecision(9, 2);
        modelBuilder.Entity<SimulationState>().HasIndex(x => x.Name).IsUnique();
        modelBuilder.Entity<OperationsCase>().Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<OperationsCase>().Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<OperationsCase>().HasIndex(x => new { x.BankId, x.Status, x.DueDate });
        modelBuilder.Entity<OperationsCase>().HasIndex(x => new { x.BankId, x.Rail, x.Reference });
        modelBuilder.Entity<OperationsCase>().HasOne(x => x.Bank).WithMany().HasForeignKey(x => x.BankId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioScenario>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioScenario>().HasIndex(x => new { x.BankId, x.Kind, x.CreatedAt });
        modelBuilder.Entity<StudioCampaign>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioCampaign>().HasIndex(x => new { x.BankId, x.Kind, x.CreatedAt });
        modelBuilder.Entity<StudioDay>().HasOne<StudioCampaign>().WithMany().HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioDebitAuthorization>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioDebitAuthorization>().HasOne<Account>().WithMany().HasForeignKey(x => x.OriginatingAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioDebitAuthorization>().HasIndex(x => new { x.BankId, x.OriginatingAccountId, x.Routing, x.Account });
        modelBuilder.Entity<StudioDebitAuthorization>().Property(x => x.Limit).HasPrecision(19, 4);
        modelBuilder.Entity<StudioAchRepair>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioAchRepair>().HasOne<AchEntry>().WithMany().HasForeignKey(x => x.OriginalEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioAchRepair>().HasOne<AchEntry>().WithMany().HasForeignKey(x => x.ReplacementEntryId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioAchRepair>().HasIndex(x => x.OriginalEntryId).IsUnique();
        modelBuilder.Entity<StudioAchRepair>().HasIndex(x => x.ReplacementEntryId).IsUnique();
        modelBuilder.Entity<StudioNote>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioNote>().HasOne<StudioCampaign>().WithMany().HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioNote>().HasOne<WireTransfer>().WithMany().HasForeignKey(x => x.WireId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioNote>().HasIndex(x => new { x.BankId, x.AvailableAt });
        modelBuilder.Entity<StudioFundingRequest>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioFundingRequest>().HasOne<WireTransfer>().WithMany().HasForeignKey(x => x.IncomingWireId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioFundingRequest>().HasIndex(x => new { x.BankId, x.CreatedAt });
        modelBuilder.Entity<StudioFundingRequest>().HasIndex(x => x.IncomingWireId).IsUnique().HasFilter("[IncomingWireId] IS NOT NULL");
        modelBuilder.Entity<StudioFundingRequest>().Property(x => x.Amount).HasPrecision(19, 4);
        modelBuilder.Entity<StudioDay>().HasIndex(x => new { x.BankId, x.Kind }).IsUnique().HasFilter("[EndedAt] IS NULL");
        modelBuilder.Entity<StudioDay>().HasIndex(x => new { x.BankId, x.StartedAt });
        modelBuilder.Entity<StudioDay>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioDay>().HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.PendingIncidentCaseId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<StudioDay>().Property(x => x.OpeningCash).HasPrecision(19, 4);
        modelBuilder.Entity<StudioDay>().Property(x => x.OpeningCustomerBalance).HasPrecision(19, 4);
        modelBuilder.Entity<StudioDay>().Property(x => x.OpeningHolds).HasPrecision(19, 4);
        modelBuilder.Entity<StudioSettings>().HasIndex(x => new { x.BankId, x.Kind }).IsUnique();
        modelBuilder.Entity<StudioSettings>().Property(x => x.Rail).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<StudioSettings>().Property(x => x.WireScenario).HasConversion<string>().HasMaxLength(32);
        modelBuilder.Entity<StudioSettings>().Property(x => x.AchScenario).HasConversion<string>().HasMaxLength(32);
        modelBuilder.Entity<StudioSettings>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollMember>().HasIndex(x => new { x.BankId, x.EmployerAccountId, x.CheckingAccountId }).IsUnique();
        modelBuilder.Entity<PayrollMember>().HasIndex(x => new { x.BankId, x.NextPayDate });
        modelBuilder.Entity<PayrollMember>().Property(x => x.NetPay).HasPrecision(19, 4);
        modelBuilder.Entity<PayrollMember>().Property(x => x.SavingsPercent).HasPrecision(5, 2);
        modelBuilder.Entity<PayrollMember>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollMember>().HasOne(x => x.EmployerAccount).WithMany().HasForeignKey(x => x.EmployerAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollMember>().HasOne(x => x.CheckingAccount).WithMany().HasForeignKey(x => x.CheckingAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PayrollMember>().HasOne(x => x.SavingsAccount).WithMany().HasForeignKey(x => x.SavingsAccountId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<BalanceReceipt>().HasIndex(x => new { x.BankId, x.PaymentKey, x.AccountCode, x.Movement }).IsUnique();
        modelBuilder.Entity<BalanceReceipt>().HasIndex(x => new { x.BankId, x.CreatedDate });
        modelBuilder.Entity<BalanceReceipt>().Property(x => x.Rail).HasConversion<string>().HasMaxLength(24);
        modelBuilder.Entity<BalanceReceipt>().Property(x => x.Before).HasPrecision(19, 4);
        modelBuilder.Entity<BalanceReceipt>().Property(x => x.Delta).HasPrecision(19, 4);
        modelBuilder.Entity<BalanceReceipt>().Property(x => x.After).HasPrecision(19, 4);
        modelBuilder.Entity<BalanceReceipt>().HasOne<Bank>().WithMany().HasForeignKey(x => x.BankId).OnDelete(DeleteBehavior.Restrict);
    }
}
