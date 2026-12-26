IF OBJECT_ID(N'dbo.LabProfiles', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LabProfiles (
        [BankId] uniqueidentifier NOT NULL CONSTRAINT PK_LabProfiles PRIMARY KEY,
        [Maker] int NOT NULL,
        [Approver] int NOT NULL,
        [Compliance] int NOT NULL,
        [Operations] int NOT NULL,
        [Network] int NOT NULL,
        [State] nvarchar(20) NOT NULL,
        [Continuous] bit NOT NULL,
        [HumanSince] datetimeoffset NULL,
        [Seed] int NOT NULL,
        [Seconds] int NOT NULL,
        [DailyCount] int NOT NULL,
        [DailyValue] decimal(19,4) NOT NULL,
        [Pending] int NOT NULL,
        [Rail] nvarchar(16) NOT NULL,
        [Scenario] nvarchar(20) NOT NULL,
        [Day] date NULL,
        [Started] datetimeoffset NULL,
        [Due] datetimeoffset NOT NULL,
        [Lease] datetimeoffset NULL,
        [Owner] uniqueidentifier NULL,
        [ClockUntil] datetimeoffset NULL,
        [RetryLimit] int NOT NULL,
        [Failures] int NOT NULL,
        [Revision] uniqueidentifier NOT NULL,
        CONSTRAINT FK_LabProfiles_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id)
    );
    CREATE INDEX IX_LabProfiles_State_Due ON dbo.LabProfiles([State], [Due]);
END;
IF OBJECT_ID(N'dbo.LabDecisions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LabDecisions (
        [Id] uniqueidentifier NOT NULL CONSTRAINT PK_LabDecisions PRIMARY KEY,
        [BankId] uniqueidentifier NOT NULL,
        [ItemId] uniqueidentifier NULL,
        [Correlation] uniqueidentifier NULL,
        [Key] nvarchar(180) NOT NULL,
        [Actor] nvarchar(120) NOT NULL,
        [Step] nvarchar(40) NOT NULL,
        [Before] nvarchar(60) NOT NULL,
        [After] nvarchar(60) NOT NULL,
        [Reason] nvarchar(500) NOT NULL,
        [At] datetimeoffset NOT NULL,
        [Day] date NOT NULL,
        [Amount] decimal(19,4) NOT NULL,
        [Rail] nvarchar(16) NOT NULL,
        [Policy] int NOT NULL,
        [Attempt] int NOT NULL,
        CONSTRAINT FK_LabDecisions_Banks_BankId FOREIGN KEY (BankId) REFERENCES dbo.Banks(Id)
    );
    CREATE UNIQUE INDEX IX_LabDecisions_BankId_Key ON dbo.LabDecisions([BankId], [Key]);
    CREATE INDEX IX_LabDecisions_BankId_At ON dbo.LabDecisions([BankId], [At]);
    CREATE INDEX IX_LabDecisions_Correlation ON dbo.LabDecisions([Correlation]);
    CREATE INDEX IX_LabDecisions_ItemId ON dbo.LabDecisions([ItemId]);
END;
