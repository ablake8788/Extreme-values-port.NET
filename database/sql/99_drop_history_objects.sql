/* ============================================================================
   99_drop_history_objects.sql
   Removes EVERY object created by database\tables\titanium_analytics_history.sql
   from PBI_Projects: 4 views, 2 procedures, 12 tables (their indexes and keys
   go with them). ALL STORED HISTORY IS LOST - files, runs, results, reports.

   Only objects of that script are named here; nothing else in PBI_Projects
   is touched. Safe to run again (DROP ... IF EXISTS, SQL Server 2016+).
   Order: views and procedures first, then tables child -> parent (foreign keys).
   The schemas ta and stg are kept; see the end to drop them too.
   To rebuild: run titanium_analytics_history.sql again.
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

/* 3. Tables - children before parents */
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

/* 4. Check: should return no rows */
SELECT s.name AS [schema], o.name, o.type_desc
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name IN (N'ta', N'stg')
ORDER BY 1, 2;
GO

/* 5. Optional - also remove the schemas (only works when they are empty).
      Remove the comment marks and run this part on its own.

IF SCHEMA_ID(N'stg') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'stg'))
    EXEC (N'DROP SCHEMA stg');
IF SCHEMA_ID(N'ta')  IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'ta'))
    EXEC (N'DROP SCHEMA ta');
GO
*/
