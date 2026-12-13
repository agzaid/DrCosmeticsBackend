-- Retires the questionnaire "Smart Beauty Assistant" that the shopping assistant replaced.
--
-- The assistant's migration (20261213093321_AddShoppingChatbot) is additive: it created the chat schema and left every
-- table of the old assistant where it was, so the previous application version could still run (DECISIONS.md, D-CHAT-1).
-- This script finishes the job, deliberately and only when an operator decides to. It MOVES the old tables into an archive
-- schema; it does not delete a single row.
--
--   $env:DatabaseName = 'LumaBeauty'; $env:ArchiveSchema = 'beauty_archive'      (PowerShell)
--   sqlcmd -S <server> -E -b -i retire-beauty-assistant.sql
--
-- DatabaseName   the database whose old assistant is being retired.
-- ArchiveSchema  where the tables are kept (default beauty_archive). The tables' rows, keys, indexes and constraints
--                survive the move; a foreign key that points at them keeps pointing at them.
--
-- When to run it: only after the version with the shopping assistant has been live and verified, and after a backup
-- (BACKUP DATABASE ... WITH COPY_ONLY, or a restore has been proven). Safe to re-run: the second run finds nothing to do.
--
-- To undo it (the application does not read the schema, so this is for an inspection or a data restore):
--   for each table T in sys.tables where schema = ArchiveSchema:  ALTER SCHEMA beauty TRANSFER ArchiveSchema.T;
--   DROP SCHEMA beauty_archive;  -- once it is empty, if the archive itself is no longer wanted
--
-- The one piece this script leaves alone is dbo.Orders.BeautyRecommendationId, a nullable column with no constraint that
-- records which routine an order came from. Its values are customer history, so dropping it is a separate, reviewed
-- decision with its own backup; the commented block at the end does it if that decision is made.
:on error exit

USE [$(DatabaseName)];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @archive sysname = N'$(ArchiveSchema)';
DECLARE @moved int = 0;

-- ---- Is this the right moment? -------------------------------------------------------------------------------------
-- 1. The new assistant must already be deployed: retiring the old tables before that leaves no assistant at all.
IF SCHEMA_ID(N'chat') IS NULL OR OBJECT_ID(N'chat.Sessions') IS NULL
BEGIN
    RAISERROR(N'The chat schema is missing: deploy the version that adds the shopping assistant before retiring the old tables.', 16, 1);
    RETURN;
END;

-- 2. Nothing may depend on the old tables from outside them. (The old code is gone from the application, but another
--    database object could still reference them, and a move it does not expect would break it silently.)
IF EXISTS (
    SELECT 1
    FROM sys.foreign_keys fk
    JOIN sys.tables parent ON parent.object_id = fk.parent_object_id
    JOIN sys.tables referenced ON referenced.object_id = fk.referenced_object_id
    WHERE SCHEMA_NAME(referenced.schema_id) = N'beauty'
      AND SCHEMA_NAME(parent.schema_id) <> N'beauty')
BEGIN
    DECLARE @outside nvarchar(400);
    SELECT TOP (1) @outside = parent.name + N'.' + fk.name
    FROM sys.foreign_keys fk
    JOIN sys.tables parent ON parent.object_id = fk.parent_object_id
    JOIN sys.tables referenced ON referenced.object_id = fk.referenced_object_id
    WHERE SCHEMA_NAME(referenced.schema_id) = N'beauty'
      AND SCHEMA_NAME(parent.schema_id) <> N'beauty';
    RAISERROR(N'%s still references a table in the beauty schema. Resolve it before retiring the schema.', 16, 1, @outside);
    RETURN;
END;

IF EXISTS (
    SELECT 1
    FROM sys.sql_expression_dependencies d
    JOIN sys.objects o ON o.object_id = d.referenced_id
    WHERE o.type IN ('V', 'P', 'FN', 'IF', 'TF', 'TR')
      AND SCHEMA_NAME(o.schema_id) = N'beauty')
BEGIN
    RAISERROR(N'A view, procedure, function or trigger still references the beauty schema. Resolve it before retiring.', 16, 1);
    RETURN;
END;

-- 3. The legacy module's data is pilot data: if there is any, say how much before moving it, so the operator can see it.
DECLARE @legacyRows nvarchar(max) = N'';
SELECT @legacyRows = @legacyRows + N'  ' + t.name + N': ' + CONVERT(nvarchar(20), SUM(p.rows)) + N' row(s)' + NCHAR(10)
FROM sys.tables t
JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
WHERE SCHEMA_NAME(t.schema_id) = N'beauty'
GROUP BY t.name
ORDER BY t.name;

-- ---- The move ------------------------------------------------------------------------------------------------------
DECLARE @statement nvarchar(max);

IF SCHEMA_ID(@archive) IS NULL
BEGIN
    SET @statement = N'CREATE SCHEMA ' + QUOTENAME(@archive) + N';';
    EXEC (@statement);
END;

DECLARE @tables TABLE (Ordinal int IDENTITY(1, 1), Name sysname, Rows bigint);
INSERT INTO @tables (Name, Rows)
SELECT t.name, SUM(p.rows)
FROM sys.tables t
JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
WHERE SCHEMA_NAME(t.schema_id) = N'beauty'
GROUP BY t.name
ORDER BY t.name;

DECLARE @name sysname, @failure nvarchar(400);
DECLARE moving CURSOR LOCAL FAST_FORWARD FOR SELECT Name FROM @tables ORDER BY Ordinal;
OPEN moving;
FETCH NEXT FROM moving INTO @name;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @statement = N'ALTER SCHEMA ' + QUOTENAME(@archive) + N' TRANSFER [beauty].' + QUOTENAME(@name) + N';';
    BEGIN TRY
        EXEC (@statement);
        SET @moved += 1;
    END TRY
    BEGIN CATCH
        -- One failure leaves the schema split between beauty and the archive; say exactly which table stopped it.
        SET @failure = ERROR_MESSAGE();
        RAISERROR(N'Moving [beauty].%s failed: %s', 16, 1, @name, @failure);
        CLOSE moving;
        DEALLOCATE moving;
        RETURN;
    END CATCH;
    FETCH NEXT FROM moving INTO @name;
END;
CLOSE moving;
DEALLOCATE moving;

IF SCHEMA_ID(N'beauty') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.tables WHERE schema_id = SCHEMA_ID(N'beauty'))
BEGIN
    SET @statement = N'DROP SCHEMA [beauty];';
    EXEC (@statement);
END;

IF @moved = 0
BEGIN
    PRINT N'Nothing to retire: the beauty schema holds no tables (already archived in [' + @archive + N']).';
END
ELSE
BEGIN
    PRINT N'Moved ' + CONVERT(nvarchar(10), @moved) + N' table(s) from [beauty] to [' + @archive + N']. Their rows, keys and indexes moved with them:';
    PRINT @legacyRows;
    PRINT N'The shopping assistant does not read this schema. Keep the archive for as long as the business wants the old routines,';
    PRINT N'then drop it in a separate, backed-up step.';
END;
GO

-- ---- Optional, and irreversible: the order attribution column ------------------------------------------------------
-- Only after the archive has been inspected and backed up, and only as its own deployment step. Uncomment to run:
--
-- IF OBJECT_ID(N'dbo.Orders') IS NOT NULL AND COL_LENGTH(N'dbo.Orders', N'BeautyRecommendationId') IS NOT NULL
-- BEGIN
--     DROP INDEX [IX_Orders_BeautyRecommendationId] ON [dbo].[Orders];
--     ALTER TABLE [dbo].[Orders] DROP COLUMN [BeautyRecommendationId];
--     PRINT N'Orders.BeautyRecommendationId dropped.';
-- END;
-- GO
