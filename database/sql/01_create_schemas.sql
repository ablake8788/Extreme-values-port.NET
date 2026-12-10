/* 01_create_schemas.sql - creates the schemas for the report history database
   Database: PBI_Projects (local SQL Server). Safe to run again.
   Next: run database\tables\titanium_analytics_history.sql in the same database. */

USE PBI_Projects;
GO

IF SCHEMA_ID(N'ta')  IS NULL EXEC (N'CREATE SCHEMA ta  AUTHORIZATION dbo');   -- core, typed history
GO
IF SCHEMA_ID(N'stg') IS NULL EXEC (N'CREATE SCHEMA stg AUTHORIZATION dbo');   -- staging, text as loaded
GO

-- Check: two rows, ta and stg
SELECT name AS [schema], SCHEMA_NAME(schema_id) AS check_name, principal_id
FROM sys.schemas WHERE name IN (N'ta', N'stg');
GO
