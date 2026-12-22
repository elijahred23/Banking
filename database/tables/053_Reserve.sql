IF OBJECT_ID(N'dbo.ReserveJournals', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReserveJournals (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_ReserveJournals PRIMARY KEY,
        PaymentKey uniqueidentifier NOT NULL, Rail nvarchar(24) NOT NULL, Movement nvarchar(16) NOT NULL,
        DebitBankId uniqueidentifier NOT NULL CONSTRAINT FK_ReserveJournals_Banks_DebitBankId REFERENCES dbo.Banks(Id),
        CreditBankId uniqueidentifier NOT NULL CONSTRAINT FK_ReserveJournals_Banks_CreditBankId REFERENCES dbo.Banks(Id),
        Amount decimal(19,4) NOT NULL, DebitClosing decimal(19,4) NOT NULL, CreditClosing decimal(19,4) NOT NULL,
        PostedUtc datetimeoffset NOT NULL,
        CONSTRAINT CK_ReserveJournal CHECK (Amount > 0 AND DebitBankId <> CreditBankId)
    );
    CREATE UNIQUE INDEX IX_ReserveJournals_PaymentKey_Rail_Movement ON dbo.ReserveJournals(PaymentKey,Rail,Movement);
    CREATE INDEX IX_ReserveJournals_DebitBankId_PostedUtc ON dbo.ReserveJournals(DebitBankId,PostedUtc);
    CREATE INDEX IX_ReserveJournals_CreditBankId_PostedUtc ON dbo.ReserveJournals(CreditBankId,PostedUtc);
END;
IF OBJECT_ID(N'dbo.ReserveMandates', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReserveMandates (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_ReserveMandates PRIMARY KEY,
        BankId uniqueidentifier NOT NULL CONSTRAINT FK_ReserveMandates_Banks_BankId REFERENCES dbo.Banks(Id),
        PreviousLimit decimal(19,4) NOT NULL, CreditLimit decimal(19,4) NOT NULL,
        EnforceWindow bit NOT NULL, Actor nvarchar(256) NOT NULL, CreatedUtc datetimeoffset NOT NULL
    );
    CREATE INDEX IX_ReserveMandates_BankId_CreatedUtc ON dbo.ReserveMandates(BankId,CreatedUtc);
END;
