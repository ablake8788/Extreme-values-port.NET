/* ============================================================================
   04_history_utility.sql - Report history database: checks and app access
   Extreme & Change Analytics Lab (Titanium Analytics)

   One script for everything you need to look at or fix around the history
   database (schemas ta / stg in PBI_Projects), on the PC (localhost) or on
   the server (.\SQLEXPRESS1). Run it whole (F5) in SSMS, or select one
   section and press F5.

     1. Instance        which SQL Server / instance / connection you are on
     2. Location        are the history objects in PBI_Projects (or by mistake in master)
     3. Inventory       schemas, tables, views, procedures (expect stg 2 tables;
                        ta 10 tables, 4 views, 2 procedures)
     4. Version 1.1     new columns + ta.TimeGap present, starter site row
     5. App access      login + database user + roles for the account the app
                        runs as (server: NT AUTHORITY\SYSTEM) - CHANGES SECURITY
     6. Saved data      runs, source files, results, time gaps, reports
     7. Optional        create the schemas only (commented out)

   Requires SQL Server 2016+. Only section 5 changes anything (adds a login /
   user / roles if missing); everything else only reads. Safe to run again.
   Before section 3-6 work, the tables must exist: run
   database\tables\titanium_analytics_history.sql (Version 1.1) first.
   Related: 01_create_schemas, 02_upgrade_history_v1_1, 03_history_queries,
            99_drop_history_full / 99_drop_history_objects (database\sql).
   ============================================================================ */


/* ----------------------------------------------------------------------------
   1. INSTANCE - where am I connected?
   ---------------------------------------------------------------------------- */
SELECT @@SERVERNAME                                   AS server_name,
       @@SERVICENAME                                  AS instance,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(20)) AS version,
       SUSER_SNAME()                                  AS my_login;

SELECT local_tcp_port, net_transport                   -- NULL / Shared memory = local connection
FROM sys.dm_exec_connections
WHERE session_id = @@SPID;
GO


/* ----------------------------------------------------------------------------
   2. LOCATION - history objects in PBI_Projects, none in master
   ---------------------------------------------------------------------------- */
SELECT 'master' AS db, s.name AS [schema], COUNT(*) AS objects
FROM master.sys.objects o JOIN master.sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name IN ('ta', 'stg') GROUP BY s.name
UNION ALL
SELECT 'PBI_Projects', s.name, COUNT(*)
FROM PBI_Projects.sys.objects o JOIN PBI_Projects.sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name IN ('ta', 'stg') GROUP BY s.name;
GO


/* ----------------------------------------------------------------------------
   3. INVENTORY - expect stg: 2 tables;  ta: 10 tables, 4 views, 2 procedures
   ---------------------------------------------------------------------------- */
USE PBI_Projects;
GO
SELECT s.name AS [schema], o.type_desc, COUNT(*) AS objects
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name IN ('ta', 'stg') AND o.type IN ('U', 'V', 'P')
GROUP BY s.name, o.type_desc
ORDER BY 1, 2;

-- every schema in the database and what it holds (ta / stg next to your own)
SELECT DISTINCT s.name AS [schema], o.type_desc
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
ORDER BY 1, 2;
GO


/* ----------------------------------------------------------------------------
   4. VERSION 1.1 - three numbers (no NULL) and one site row (Jensen Beach)
   ---------------------------------------------------------------------------- */
USE PBI_Projects;
GO
SELECT COL_LENGTH('ta.SourceFile',  'SourceType')    AS SourceType,
       COL_LENGTH('ta.AnalysisRun', 'MaxGapMinutes') AS MaxGapMinutes,
       OBJECT_ID('ta.TimeGap')                       AS TimeGapTable;

IF OBJECT_ID('ta.Site') IS NOT NULL
    SELECT * FROM ta.Site;
ELSE
    SELECT 'ta.Site missing - run titanium_analytics_history.sql' AS problem;
GO


/* ----------------------------------------------------------------------------
   5. APP ACCESS - the account the app runs as (server: NT AUTHORITY\SYSTEM).
      Adds the login, the database user and the roles if missing.
      On the PC the app runs as you (Windows login) - this section is not needed.
   ---------------------------------------------------------------------------- */
USE master;
GO
IF SUSER_ID(N'NT AUTHORITY\SYSTEM') IS NULL
    CREATE LOGIN [NT AUTHORITY\SYSTEM] FROM WINDOWS;
GO
USE PBI_Projects;
GO
IF USER_ID(N'NT AUTHORITY\SYSTEM') IS NULL
    CREATE USER [NT AUTHORITY\SYSTEM] FOR LOGIN [NT AUTHORITY\SYSTEM];
ALTER ROLE db_datareader ADD MEMBER [NT AUTHORITY\SYSTEM];
ALTER ROLE db_datawriter ADD MEMBER [NT AUTHORITY\SYSTEM];
IF SCHEMA_ID('ta') IS NOT NULL
    GRANT EXECUTE ON SCHEMA::ta TO [NT AUTHORITY\SYSTEM];
ELSE
    PRINT 'Schema ta missing - run titanium_analytics_history.sql, then this section again.';
GO
-- check: SYSTEM with db_datareader and db_datawriter
SELECT dp.name AS member, r.name AS role
FROM sys.database_role_members m
JOIN sys.database_principals r  ON r.principal_id  = m.role_principal_id
JOIN sys.database_principals dp ON dp.principal_id = m.member_principal_id
WHERE dp.name = N'NT AUTHORITY\SYSTEM';
GO


/* ----------------------------------------------------------------------------
   6. SAVED DATA - what "Save to history" stored (newest first)
   ---------------------------------------------------------------------------- */
USE PBI_Projects;
GO
IF OBJECT_ID('ta.vw_RunHistory') IS NULL
    SELECT 'history tables missing - run titanium_analytics_history.sql' AS problem;
ELSE
BEGIN
    SELECT * FROM ta.vw_RunHistory ORDER BY RunAtUtc DESC;
    SELECT SourceFileId, FileName, SourceType, ReadingCount, LoadStatus, LoadMessage, LoadedAtUtc
    FROM ta.SourceFile ORDER BY SourceFileId DESC;
    SELECT AnalysisRunId, COUNT(*) AS results FROM ta.AnalysisResult GROUP BY AnalysisRunId ORDER BY AnalysisRunId DESC;
    SELECT * FROM ta.TimeGap ORDER BY AnalysisRunId DESC, GapNumber;
    SELECT ReportId, AnalysisRunId, FileName, AISource, GeneratedAtUtc FROM ta.Report ORDER BY ReportId DESC;
END
GO
-- more detail per run (parameters, states, non-Normal readings): 03_history_queries.sql


/* ----------------------------------------------------------------------------
   7. OPTIONAL - create the schemas only (titanium_analytics_history.sql does this too)
   ---------------------------------------------------------------------------- */
--USE PBI_Projects;
--GO
--IF SCHEMA_ID(N'ta')  IS NULL EXEC (N'CREATE SCHEMA ta  AUTHORIZATION dbo');
--GO
--IF SCHEMA_ID(N'stg') IS NULL EXEC (N'CREATE SCHEMA stg AUTHORIZATION dbo');
--GO
--SELECT name FROM sys.schemas WHERE name IN (N'ta', N'stg');
