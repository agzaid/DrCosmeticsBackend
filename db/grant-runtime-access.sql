-- Gives the web application's identity exactly the access it needs, and nothing else.
-- Run as a sysadmin AFTER provision.sql and the schema script (the sequence must already exist).
--
--   $env:DatabaseName = 'LumaBeauty'; $env:AppPrincipal = 'IIS APPPOOL\LumaBeauty'      (PowerShell)
--   sqlcmd -S <server> -E -b -i grant-runtime-access.sql
--
-- sqlcmd reads its scripting variables from the environment, which is the reliable way to pass a value that
-- contains a space (IIS APPPOOL\<pool> does); on the command line they would need -v with nested quotes.
--
-- DatabaseName  the database provisioned by provision.sql.
-- AppPrincipal  the Windows identity the application runs as (IIS application pool identity, a service account,
--               or DOMAIN\account). For a SQL-authentication login create the login yourself and skip the
--               CREATE LOGIN step below.
--
-- The application may read and write rows and take order numbers. It may NOT create, alter or drop anything:
-- schema changes are applied by a separate deployment account (grant-deploy-access.sql). Safe to re-run.
:on error exit

USE [master];
GO
IF SUSER_ID(N'$(AppPrincipal)') IS NULL
BEGIN
    CREATE LOGIN [$(AppPrincipal)] FROM WINDOWS;
END
GO

USE [$(DatabaseName)];
GO

IF DATABASE_PRINCIPAL_ID(N'luma_app_runtime') IS NULL
BEGIN
    CREATE ROLE [luma_app_runtime];
END
GO

ALTER ROLE [db_datareader] ADD MEMBER [luma_app_runtime];
ALTER ROLE [db_datawriter] ADD MEMBER [luma_app_runtime];

-- NEXT VALUE FOR needs UPDATE on the sequence.
GRANT UPDATE ON OBJECT::[dbo].[OrderNumberSeq] TO [luma_app_runtime];
GRANT UPDATE ON OBJECT::[dbo].[InvoiceNumberSeq] TO [luma_app_runtime];
GO

IF DATABASE_PRINCIPAL_ID(N'$(AppPrincipal)') IS NULL
BEGIN
    CREATE USER [$(AppPrincipal)] FOR LOGIN [$(AppPrincipal)];
END
GO

ALTER ROLE [luma_app_runtime] ADD MEMBER [$(AppPrincipal)];
GO

PRINT 'Runtime access granted to $(AppPrincipal) on $(DatabaseName).';
GO
