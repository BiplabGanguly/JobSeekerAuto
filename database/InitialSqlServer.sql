IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetRoles] (
        [Id] nvarchar(450) NOT NULL,
        [Name] nvarchar(256) NULL,
        [NormalizedName] nvarchar(256) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoles] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUsers] (
        [Id] nvarchar(450) NOT NULL,
        [UserName] nvarchar(256) NULL,
        [NormalizedUserName] nvarchar(256) NULL,
        [Email] nvarchar(256) NULL,
        [NormalizedEmail] nvarchar(256) NULL,
        [EmailConfirmed] bit NOT NULL,
        [PasswordHash] nvarchar(max) NULL,
        [SecurityStamp] nvarchar(max) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        [PhoneNumber] nvarchar(max) NULL,
        [PhoneNumberConfirmed] bit NOT NULL,
        [TwoFactorEnabled] bit NOT NULL,
        [LockoutEnd] datetimeoffset NULL,
        [LockoutEnabled] bit NOT NULL,
        [AccessFailedCount] int NOT NULL,
        CONSTRAINT [PK_AspNetUsers] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [JobsScrapData] (
        [id] int NOT NULL IDENTITY,
        [posted_date] date NOT NULL,
        [text] nvarchar(max) NOT NULL,
        [mail] nvarchar(255) NOT NULL,
        CONSTRAINT [PK_JobsScrapData] PRIMARY KEY ([id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetRoleClaims] (
        [Id] int NOT NULL IDENTITY,
        [RoleId] nvarchar(450) NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserClaims] (
        [Id] int NOT NULL IDENTITY,
        [UserId] nvarchar(450) NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserLogins] (
        [LoginProvider] nvarchar(450) NOT NULL,
        [ProviderKey] nvarchar(450) NOT NULL,
        [ProviderDisplayName] nvarchar(max) NULL,
        [UserId] nvarchar(450) NOT NULL,
        CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]),
        CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserRoles] (
        [UserId] nvarchar(450) NOT NULL,
        [RoleId] nvarchar(450) NOT NULL,
        CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]),
        CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [AspNetUserTokens] (
        [UserId] nvarchar(450) NOT NULL,
        [LoginProvider] nvarchar(450) NOT NULL,
        [Name] nvarchar(450) NOT NULL,
        [Value] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]),
        CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Jobs] (
        [Id] int NOT NULL IDENTITY,
        [Source] nvarchar(50) NOT NULL,
        [OwnerId] nvarchar(450) NULL,
        [PostedDate] date NULL,
        [ScrapDataId] int NULL,
        [HrEmail] nvarchar(max) NOT NULL,
        [ExternalId] nvarchar(128) NOT NULL,
        [Employer] nvarchar(max) NOT NULL,
        [Title] nvarchar(max) NOT NULL,
        [Location] nvarchar(max) NOT NULL,
        [Arrangement] int NOT NULL,
        [RemoteCountries] nvarchar(max) NOT NULL,
        [Employment] int NOT NULL,
        [Level] int NOT NULL,
        [MinimumYears] decimal(6,2) NULL,
        [Skills] nvarchar(max) NOT NULL,
        [Description] nvarchar(max) NOT NULL,
        [ApplicationUrl] nvarchar(max) NOT NULL,
        [IsOpen] bit NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        [Mode] int NOT NULL,
        CONSTRAINT [PK_Jobs] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Jobs_AspNetUsers_OwnerId] FOREIGN KEY ([OwnerId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Preferences] (
        [UserId] nvarchar(450) NOT NULL,
        [Titles] nvarchar(max) NOT NULL,
        [Locations] nvarchar(max) NOT NULL,
        [Arrangement] int NOT NULL,
        [RemoteCountry] nvarchar(max) NOT NULL,
        [Employment] int NOT NULL,
        [Level] int NOT NULL,
        [DailyLimit] int NOT NULL,
        [TimeZoneId] nvarchar(max) NOT NULL,
        [AutoApplyEnabled] bit NOT NULL,
        [AllowRealSubmissions] bit NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_Preferences] PRIMARY KEY ([UserId]),
        CONSTRAINT [CK_Preferences_DailyLimit] CHECK ([DailyLimit] BETWEEN 1 AND 30),
        CONSTRAINT [FK_Preferences_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Profiles] (
        [UserId] nvarchar(450) NOT NULL,
        [FirstName] nvarchar(max) NOT NULL,
        [LastName] nvarchar(max) NOT NULL,
        [Email] nvarchar(max) NOT NULL,
        [Phone] nvarchar(max) NOT NULL,
        [Skills] nvarchar(max) NOT NULL,
        [YearsExperience] decimal(6,2) NOT NULL,
        [ScreeningAnswers] nvarchar(max) NOT NULL,
        [ResumeFile] nvarchar(max) NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_Profiles] PRIMARY KEY ([UserId]),
        CONSTRAINT [FK_Profiles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [SenderAccounts] (
        [UserId] nvarchar(450) NOT NULL,
        [TransportId] nvarchar(max) NOT NULL,
        [Address] nvarchar(max) NOT NULL,
        [ProtectedPassword] nvarchar(max) NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_SenderAccounts] PRIMARY KEY ([UserId]),
        CONSTRAINT [FK_SenderAccounts_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE TABLE [Applications] (
        [Id] int NOT NULL IDENTITY,
        [UserId] nvarchar(450) NOT NULL,
        [JobPostingId] int NOT NULL,
        [Status] int NOT NULL,
        [Mode] int NOT NULL,
        [Reason] nvarchar(max) NOT NULL,
        [ConfirmationId] nvarchar(max) NULL,
        [AttemptKey] nvarchar(max) NULL,
        [ReservedUtc] datetime2 NULL,
        [EmailStatus] int NOT NULL,
        [EmailRecipient] nvarchar(max) NOT NULL,
        [RecruiterEmail] nvarchar(max) NOT NULL,
        [RecipientRoleKey] nvarchar(64) NULL,
        [SentUtc] datetime2 NULL,
        [EmailCompany] nvarchar(max) NOT NULL,
        [EmailRole] nvarchar(max) NOT NULL,
        [EmailApplyUrl] nvarchar(max) NOT NULL,
        [EmailInformation] nvarchar(max) NOT NULL,
        [SenderVersion] datetime2 NULL,
        [AnalysisKey] nvarchar(max) NOT NULL,
        [EmailProcessedUtc] datetime2 NULL,
        [EmailDeliveryNote] nvarchar(max) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [UpdatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_Applications] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Applications_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_Applications_Jobs_JobPostingId] FOREIGN KEY ([JobPostingId]) REFERENCES [Jobs] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_EmailStatus] ON [Applications] ([EmailStatus]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_JobPostingId] ON [Applications] ([JobPostingId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_Status] ON [Applications] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Applications_UserId_JobPostingId] ON [Applications] ([UserId], [JobPostingId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Applications_UserId_Mode_RecipientRoleKey] ON [Applications] ([UserId], [Mode], [RecipientRoleKey]) WHERE [RecipientRoleKey] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_UserId_ReservedUtc] ON [Applications] ([UserId], [ReservedUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_UserId_SentUtc] ON [Applications] ([UserId], [SentUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Applications_UserId_UpdatedUtc] ON [Applications] ([UserId], [UpdatedUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [AspNetRoleClaims] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [RoleNameIndex] ON [AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserClaims_UserId] ON [AspNetUserClaims] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserLogins_UserId] ON [AspNetUserLogins] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [AspNetUserRoles] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [EmailIndex] ON [AspNetUsers] ([NormalizedEmail]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UserNameIndex] ON [AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Jobs_OwnerId_IsOpen] ON [Jobs] ([OwnerId], [IsOpen]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Jobs_OwnerId_ScrapDataId_Mode] ON [Jobs] ([OwnerId], [ScrapDataId], [Mode]) WHERE [OwnerId] IS NOT NULL AND [ScrapDataId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Jobs_Source_ExternalId] ON [Jobs] ([Source], [ExternalId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Jobs_Source_IsOpen] ON [Jobs] ([Source], [IsOpen]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_JobsScrapData_posted_date] ON [JobsScrapData] ([posted_date]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    CREATE INDEX [IX_Preferences_AutoApplyEnabled] ON [Preferences] ([AutoApplyEnabled]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213072429_InitialSqlServer'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261213072429_InitialSqlServer', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213085237_LimitDailyMailToTen'
)
BEGIN
    UPDATE [Preferences] SET [DailyLimit] = 10 WHERE [DailyLimit] > 10
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213085237_LimitDailyMailToTen'
)
BEGIN
    ALTER TABLE [Preferences] DROP CONSTRAINT [CK_Preferences_DailyLimit];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213085237_LimitDailyMailToTen'
)
BEGIN
    EXEC(N'ALTER TABLE [Preferences] ADD CONSTRAINT [CK_Preferences_DailyLimit] CHECK ([DailyLimit] BETWEEN 1 AND 10)');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261213085237_LimitDailyMailToTen'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261213085237_LimitDailyMailToTen', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216184351_UseLocation'
)
BEGIN
    ALTER TABLE [Preferences] ADD [UseLocation] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216184351_UseLocation'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216184351_UseLocation', N'10.0.16');
END;

COMMIT;
GO

