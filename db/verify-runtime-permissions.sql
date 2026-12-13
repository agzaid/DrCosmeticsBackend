-- Proves the runtime grant is sufficient and minimal: operations the application performs must work, and
-- schema changes must be refused. Run as a sysadmin AFTER the schema script and grant-runtime-access.sql.
--
--   $env:DatabaseName = 'LumaBeauty'; $env:AppPrincipal = 'IIS APPPOOL\LumaBeauty'      (PowerShell)
--   sqlcmd -S <server> -E -b -i verify-runtime-permissions.sql
--
-- (sqlcmd reads scripting variables from the environment; see grant-runtime-access.sql for why that is used.)
--
-- Every probe runs as the application principal (EXECUTE AS USER) inside a transaction that is rolled back; the
-- allowed probes touch zero rows, so nothing changes (a sequence value is consumed). Exit code is non-zero if
-- any probe behaves unexpectedly.
:on error exit
USE [$(DatabaseName)];
GO
SET NOCOUNT ON;

DECLARE @failures int = 0;
DECLARE @probe nvarchar(max);
DECLARE @label nvarchar(200);

DECLARE @probes TABLE (Ordinal int IDENTITY(1, 1), Allowed bit, Label nvarchar(200), Statement nvarchar(max));
INSERT INTO @probes (Allowed, Label, Statement) VALUES
    (1, N'read business tables',            N'SELECT TOP (1) Id FROM dbo.Orders'),
    (1, N'read the migration history',      N'SELECT COUNT(*) FROM dbo.__EFMigrationsHistory'),
    (1, N'read identity tables',            N'SELECT TOP (1) Id FROM dbo.AspNetUsers'),
    (1, N'insert rows',                     N'INSERT INTO dbo.Brands (Id, Name, Origin) SELECT N''probe'', N''probe'', N''probe'' WHERE 1 = 0'),
    (1, N'update rows',                     N'UPDATE dbo.ProductVariants SET Stock = Stock WHERE 1 = 0'),
    (1, N'delete rows',                     N'DELETE FROM dbo.CheckoutIdempotency WHERE 1 = 0'),
    (1, N'read file records',               N'SELECT TOP (1) Id FROM document.Files'),
    (1, N'insert file records',             N'INSERT INTO document.Files (Id, Kind, OriginalName, StoredName, ContentType, SizeBytes, UploadedAtUtc) SELECT NEWID(), N''Image'', N''probe'', N''probe'', N''image/png'', 1, SYSUTCDATETIME() WHERE 1 = 0'),
    (1, N'delete file records',             N'DELETE FROM document.Files WHERE 1 = 0'),
    (1, N'read the assistant''s settings',   N'SELECT TOP (1) Enabled FROM chat.Settings'),
    (1, N'record an assistant session',     N'INSERT INTO chat.Sessions (Id, SecretHash, CreatedAtUtc, ExpiresAtUtc, ConsentedAtUtc, NoticeVersion, Language, MessageCount, TokensUsed, ConversationMessageCount, DayMessageCount, DayTokenCount) SELECT NEWID(), REPLICATE(''0'', 64), SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME(), ''2026-12'', ''en'', 0, 0, 0, 0, 0 WHERE 1 = 0'),
    (1, N'read the assistant''s usage',      N'SELECT TOP (1) Requests FROM chat.UsageDaily'),
    (1, N'delete an expired assistant row',  N'DELETE FROM chat.Sessions WHERE 1 = 0'),
    (1, N'take the next order number',      N'SELECT NEXT VALUE FOR dbo.OrderNumberSeq'),
    (1, N'take the next invoice number',    N'SELECT NEXT VALUE FOR dbo.InvoiceNumberSeq'),
    (0, N'create a table',                  N'CREATE TABLE dbo.__luma_probe (Id int)'),
    (0, N'create a table in the document schema', N'CREATE TABLE document.__luma_probe (Id int)'),
    (0, N'alter a table',                   N'ALTER TABLE dbo.Brands ADD __luma_probe int NULL'),
    (0, N'drop a table',                    N'DROP TABLE dbo.Brands'),
    (0, N'truncate a table',                N'TRUNCATE TABLE dbo.Brands'),
    (0, N'create an index',                 N'CREATE INDEX __luma_probe ON dbo.Brands (Name)'),
    (0, N'alter the sequence',               N'ALTER SEQUENCE dbo.OrderNumberSeq RESTART WITH 1');

DECLARE probe_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT Allowed, Label, Statement FROM @probes ORDER BY Ordinal;
DECLARE @allowed bit;
OPEN probe_cursor;
FETCH NEXT FROM probe_cursor INTO @allowed, @label, @probe;

WHILE @@FETCH_STATUS = 0
BEGIN
    DECLARE @worked bit = 0;
    DECLARE @error nvarchar(400) = NULL;

    BEGIN TRY
        EXECUTE AS USER = N'$(AppPrincipal)';
        BEGIN TRANSACTION;
        EXEC sp_executesql @probe;
        SET @worked = 1;
        ROLLBACK TRANSACTION;
        REVERT;
    END TRY
    BEGIN CATCH
        SET @error = ERROR_MESSAGE();
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        IF ORIGINAL_LOGIN() IS NOT NULL AND SUSER_NAME() <> ORIGINAL_LOGIN() REVERT;
    END CATCH;

    IF @allowed = 1 AND @worked = 1
        PRINT 'PASS  allowed: ' + @label;
    ELSE IF @allowed = 0 AND @worked = 0
        PRINT 'PASS  denied:  ' + @label;
    ELSE
    BEGIN
        SET @failures += 1;
        PRINT 'FAIL  ' + CASE WHEN @allowed = 1 THEN 'should have worked: ' ELSE 'should have been refused: ' END
            + @label + COALESCE(N' -> ' + @error, N'');
    END;

    FETCH NEXT FROM probe_cursor INTO @allowed, @label, @probe;
END;

CLOSE probe_cursor;
DEALLOCATE probe_cursor;

IF @failures > 0
    RAISERROR(N'%d permission probe(s) behaved unexpectedly.', 16, 1, @failures);
ELSE
    PRINT 'All permission probes behaved as expected for $(AppPrincipal).';
GO
