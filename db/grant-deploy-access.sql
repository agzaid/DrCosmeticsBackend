-- Gives a DEPLOYMENT identity the right to apply the schema script, and nothing the web application has.
-- Run as a sysadmin AFTER provision.sql.
--
--   $env:DatabaseName = 'LumaBeauty'; $env:DeployPrincipal = 'DOMAIN\luma-deploy'      (PowerShell)
--   sqlcmd -S <server> -E -b -i grant-deploy-access.sql
--
-- sqlcmd reads its scripting variables from the environment, which is the reliable way to pass a value that
-- contains a space; on the command line they would need -v with nested quotes.
--
-- The deploy identity is a person or a pipeline, used only while applying LumaBeauty.sql. It is NEVER the
-- identity the site runs as: a compromised website must not be able to change the schema.
-- Safe to re-run.
:on error exit

USE [master];
GO
IF SUSER_ID(N'$(DeployPrincipal)') IS NULL
BEGIN
    CREATE LOGIN [$(DeployPrincipal)] FROM WINDOWS;
END
GO

USE [$(DatabaseName)];
GO

IF DATABASE_PRINCIPAL_ID(N'luma_schema_deploy') IS NULL
BEGIN
    CREATE ROLE [luma_schema_deploy];
END
GO

-- DDL for tables, indexes, constraints and the sequence, plus the rows the migration history table needs.
ALTER ROLE [db_ddladmin] ADD MEMBER [luma_schema_deploy];
ALTER ROLE [db_datareader] ADD MEMBER [luma_schema_deploy];
ALTER ROLE [db_datawriter] ADD MEMBER [luma_schema_deploy];
GO

IF DATABASE_PRINCIPAL_ID(N'$(DeployPrincipal)') IS NULL
BEGIN
    CREATE USER [$(DeployPrincipal)] FOR LOGIN [$(DeployPrincipal)];
END
GO

ALTER ROLE [luma_schema_deploy] ADD MEMBER [$(DeployPrincipal)];
GO

PRINT 'Schema deployment access granted to $(DeployPrincipal) on $(DatabaseName).';
GO
