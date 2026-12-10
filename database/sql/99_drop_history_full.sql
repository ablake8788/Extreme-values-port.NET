/* ============================================================================
   99_drop_history_full.sql
   FULL DROP of everything created by database\tables\titanium_analytics_history.sql
   (and database\sql\01_create_schemas.sql) in PBI_Projects:
     4 views, 2 procedures, 12 tables (with their keys and indexes),
     then the schemas ta and stg.
   ALL STORED HISTORY IS LOST - source files, runs, results and reports.

   Nothing else in PBI_Projects is touched. Safe to run again (IF EXISTS).
   If ta or stg still holds an object NOT made by the history script, that
   schema is kept and listed at the end - nothing foreign is dropped.
   To rebuild: 01_create_schemas.sql, then titanium_analytics_history.sql.
   ============================================================================ */

USE PBI_Projects;
GO

/* 1. Views */
DROP VIEW IF EXISTS ta.vw_RunHistory;
DROP VIEW IF EXISTS ta.vw_AnalysisResult_CsvLayout;
DROP VIEW IF EXISTS ta.vw_Reading;
DROP VIEW IF EXISTS ta.vw_RawReading_SourceLayout;
GO

/* 2. Procedures */
DROP PROCEDURE IF EXISTS ta.usp_LoadAnalysisResults;
DROP PROCEDURE IF EXISTS ta.usp_LoadRawReadings;
GO

/* 3. Tables - children before parents (foreign keys) */
DROP TABLE IF EXISTS ta.Report;              -- -> AnalysisRun, ResultFile, ReferenceDocument
DROP TABLE IF EXISTS ta.AnalysisResult;      -- -> AnalysisRun
DROP TABLE IF EXISTS stg.AnalysisResult;
DROP TABLE IF EXISTS ta.TimeGap;             -- -> AnalysisRun
DROP TABLE IF EXISTS ta.ResultFile;          -- -> AnalysisRun
DROP TABLE IF EXISTS ta.AnalysisRun;         -- -> SourceFile, Sensor
DROP TABLE IF EXISTS ta.ReferenceDocument;
DROP TABLE IF EXISTS ta.RawReading;          -- -> SourceFile, Sensor
DROP TABLE IF EXISTS stg.RawReading;
DROP TABLE IF EXISTS ta.SourceFile;          -- -> Sensor
DROP TABLE IF EXISTS ta.Sensor;              -- -> Site
DROP TABLE IF EXISTS ta.Site;
GO

/* 4. Schemas - only when empty */
IF SCHEMA_ID(N'stg') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'stg'))
   AND NOT EXISTS (SELECT 1 FROM sys.types   WHERE schema_id = SCHEMA_ID(N'stg'))
    EXEC (N'DROP SCHEMA stg');
GO
IF SCHEMA_ID(N'ta') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'ta'))
   AND NOT EXISTS (SELECT 1 FROM sys.types   WHERE schema_id = SCHEMA_ID(N'ta'))
    EXEC (N'DROP SCHEMA ta');
GO

/* 5. Check - both queries should return no rows */
SELECT name AS remaining_schema FROM sys.schemas WHERE name IN (N'ta', N'stg');
SELECT s.name AS [schema], o.name AS remaining_object, o.type_desc
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name IN (N'ta', N'stg')
ORDER BY 1, 2;
GO
