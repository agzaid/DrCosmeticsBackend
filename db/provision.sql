-- LumaBeauty database provisioning. Run ONCE per environment, as a sysadmin, BEFORE the schema script.
-- It is deliberately separate from the schema so a deployment controls creation, collation and recovery.
--
--   sqlcmd -S <server> -E -b -v DatabaseName=LumaBeauty RecoveryModel=FULL -i provision.sql
--   (-C trusts the server certificate: only for a local test server.)
--
-- DatabaseName   the database to create (a staging copy uses its own name).
-- RecoveryModel  FULL (recommended: point-in-time restore, needs scheduled log backups) or SIMPLE.
--
-- Safe to re-run: an existing database is left alone, but one with the WRONG collation is refused, because
-- Arabic names would then sort and compare differently from what the application and its tests expect.
:on error exit

IF DB_ID(N'$(DatabaseName)') IS NULL
BEGIN
    CREATE DATABASE [$(DatabaseName)] COLLATE Arabic_100_CI_AI;
    PRINT 'Created database $(DatabaseName) with collation Arabic_100_CI_AI.';
END
ELSE IF CAST(DATABASEPROPERTYEX(N'$(DatabaseName)', 'Collation') AS nvarchar(128)) <> N'Arabic_100_CI_AI'
BEGIN
    RAISERROR(N'Database $(DatabaseName) exists with a collation other than Arabic_100_CI_AI.', 16, 1);
END
GO

ALTER DATABASE [$(DatabaseName)] SET RECOVERY $(RecoveryModel);
GO

PRINT 'Database $(DatabaseName) is ready.';
GO
