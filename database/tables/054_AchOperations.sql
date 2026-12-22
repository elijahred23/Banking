IF OBJECT_ID(N'dbo.AchDeskSettings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchDeskSettings (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchDeskSettings PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        Timed bit NOT NULL,
        Managed bit NOT NULL,
        CONSTRAINT FK_AchDeskSettings_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id)
    );
    CREATE UNIQUE INDEX IX_AchDeskSettings_BankId ON dbo.AchDeskSettings(BankId);
END;
IF OBJECT_ID(N'dbo.AchCompanies', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchCompanies (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchCompanies PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        CompanyId nvarchar(10) NOT NULL,
        [Name] nvarchar(16) NOT NULL,
        AccountId uniqueidentifier NOT NULL,
        [Active] bit NOT NULL,
        SameDay bit NOT NULL,
        Prefund bit NOT NULL,
        DailyCredits decimal(19,4) NOT NULL,
        DailyDebits decimal(19,4) NOT NULL,
        PerEntry decimal(19,4) NOT NULL,
        Rolling decimal(19,4) NOT NULL,
        ReviewAbove decimal(19,4) NOT NULL,
        Fee decimal(19,4) NOT NULL,
        [Allowed] nvarchar(48) NOT NULL,
        Originator nvarchar(120) NOT NULL,
        Risk nvarchar(16) NOT NULL,
        CONSTRAINT FK_AchCompanies_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchCompanies_Accounts_AccountId FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id)
    );
    CREATE UNIQUE INDEX IX_AchCompanies_BankId_CompanyId ON dbo.AchCompanies(BankId, CompanyId);
    CREATE INDEX IX_AchCompanies_AccountId ON dbo.AchCompanies(AccountId);
END;
IF OBJECT_ID(N'dbo.AchControls', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchControls (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchControls PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        AccountId uniqueidentifier NOT NULL,
        CompanyId nvarchar(10) NOT NULL,
        Kind nvarchar(24) NOT NULL,
        Routing nvarchar(9) NOT NULL,
        [Target] nvarchar(17) NOT NULL,
        [Limit] decimal(19,4) NOT NULL,
        [Starts] date NOT NULL,
        [Expires] date NOT NULL,
        Evidence nvarchar(240) NOT NULL,
        [Active] bit NOT NULL,
        UsedBy uniqueidentifier NULL,
        [Actor] nvarchar(120) NOT NULL,
        Created datetimeoffset NOT NULL,
        CONSTRAINT FK_AchControls_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchControls_Accounts_AccountId FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id)
    );
    CREATE INDEX IX_AchControls_BankId_CompanyId_Kind ON dbo.AchControls(BankId, CompanyId, Kind);
    CREATE INDEX IX_AchControls_AccountId ON dbo.AchControls(AccountId);
END;
IF OBJECT_ID(N'dbo.AchFlows', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchFlows (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchFlows PRIMARY KEY,
        EntryId uniqueidentifier NOT NULL,
        Stage nvarchar(24) NOT NULL,
        Reason nvarchar(350) NOT NULL,
        Fee decimal(19,4) NOT NULL,
        Accepted datetimeoffset NULL,
        DistributionDue datetimeoffset NULL,
        [Distributed] datetimeoffset NULL,
        SettlementDue datetimeoffset NULL,
        Settled datetimeoffset NULL,
        Posted datetimeoffset NULL,
        GroupId uniqueidentifier NULL,
        ReturnGroupId uniqueidentifier NULL,
        ReturnDue datetimeoffset NULL,
        Returned datetimeoffset NULL,
        ReturnCode nvarchar(3) NOT NULL,
        [Window] nvarchar(24) NOT NULL,
        Timed bit NOT NULL,
        RiskCleared bit NOT NULL,
        ReleasedBy nvarchar(120) NOT NULL,
        CONSTRAINT FK_AchFlows_AchEntries_EntryId FOREIGN KEY (EntryId) REFERENCES dbo.AchEntries(Id)
    );
    CREATE UNIQUE INDEX IX_AchFlows_EntryId ON dbo.AchFlows(EntryId);
    CREATE INDEX IX_AchFlows_Stage_SettlementDue ON dbo.AchFlows(Stage, SettlementDue);
    CREATE INDEX IX_AchFlows_GroupId ON dbo.AchFlows(GroupId);
    CREATE INDEX IX_AchFlows_ReturnGroupId ON dbo.AchFlows(ReturnGroupId);
END;
IF OBJECT_ID(N'dbo.AchActivities', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchActivities (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchActivities PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        EntryId uniqueidentifier NULL,
        Kind nvarchar(32) NOT NULL,
        Detail nvarchar(500) NOT NULL,
        [Actor] nvarchar(120) NOT NULL,
        [At] datetimeoffset NOT NULL,
        CONSTRAINT FK_AchActivities_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchActivities_AchEntries_EntryId FOREIGN KEY (EntryId) REFERENCES dbo.AchEntries(Id)
    );
    CREATE INDEX IX_AchActivities_BankId_At ON dbo.AchActivities(BankId, [At]);
    CREATE INDEX IX_AchActivities_EntryId ON dbo.AchActivities(EntryId);
END;
IF OBJECT_ID(N'dbo.AchPlans', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchPlans (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchPlans PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        EntryId uniqueidentifier NOT NULL,
        Label nvarchar(80) NOT NULL,
        EveryDays int NOT NULL,
        [NextDate] date NOT NULL,
        [Active] bit NOT NULL,
        [Actor] nvarchar(120) NOT NULL,
        CONSTRAINT FK_AchPlans_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchPlans_AchEntries_EntryId FOREIGN KEY (EntryId) REFERENCES dbo.AchEntries(Id)
    );
    CREATE INDEX IX_AchPlans_BankId_Active_NextDate ON dbo.AchPlans(BankId, Active, NextDate);
    CREATE INDEX IX_AchPlans_EntryId ON dbo.AchPlans(EntryId);
END;
IF OBJECT_ID(N'dbo.AchUploads', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchUploads (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchUploads PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        AccountId uniqueidentifier NOT NULL,
        [Reference] nvarchar(64) NOT NULL,
        [Original] nvarchar(max) NOT NULL,
        [Result] nvarchar(500) NOT NULL,
        [Actor] nvarchar(120) NOT NULL,
        [At] datetimeoffset NOT NULL,
        CONSTRAINT FK_AchUploads_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchUploads_Accounts_AccountId FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id)
    );
    CREATE UNIQUE INDEX IX_AchUploads_BankId_Reference ON dbo.AchUploads(BankId, Reference);
    CREATE INDEX IX_AchUploads_AccountId ON dbo.AchUploads(AccountId);
END;
IF OBJECT_ID(N'dbo.AchLinks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AchLinks (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AchLinks PRIMARY KEY,
        BankId uniqueidentifier NOT NULL,
        EntryId uniqueidentifier NOT NULL,
        SourceId uniqueidentifier NULL,
        UploadId uniqueidentifier NULL,
        Kind nvarchar(24) NOT NULL,
        CONSTRAINT FK_AchLinks_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id),
        CONSTRAINT FK_AchLinks_AchEntries_EntryId FOREIGN KEY (EntryId) REFERENCES dbo.AchEntries(Id),
        CONSTRAINT FK_AchLinks_AchEntries_SourceId FOREIGN KEY (SourceId) REFERENCES dbo.AchEntries(Id),
        CONSTRAINT FK_AchLinks_AchUploads_UploadId FOREIGN KEY (UploadId) REFERENCES dbo.AchUploads(Id)
    );
    CREATE INDEX IX_AchLinks_BankId_Kind ON dbo.AchLinks(BankId, Kind);
    CREATE UNIQUE INDEX IX_AchLinks_EntryId ON dbo.AchLinks(EntryId);
    CREATE INDEX IX_AchLinks_SourceId ON dbo.AchLinks(SourceId);
    CREATE INDEX IX_AchLinks_UploadId ON dbo.AchLinks(UploadId);
END;
IF COL_LENGTH(N'dbo.AchLedgerEntries', N'BankId') IS NULL
BEGIN
    ALTER TABLE dbo.AchLedgerEntries ADD BankId uniqueidentifier NULL
        CONSTRAINT FK_AchLedgerEntries_Banks_BankId REFERENCES dbo.Banks(Id);
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AchLedgerEntries') AND name = N'IX_AchLedgerEntries_BankId_CreatedDate')
    EXEC(N'CREATE INDEX IX_AchLedgerEntries_BankId_CreatedDate ON dbo.AchLedgerEntries(BankId, CreatedDate)');
