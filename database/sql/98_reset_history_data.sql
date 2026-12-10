/* ============================================================================
   98_reset_history_data.sql - empty the history database (keep the tables)
   Extreme & Change Analytics Lab (Titanium Analytics), history database PBI_Projects

   1. SUMMARY  rows in every history table, and the totals (always shown)
   2. RESET    deletes ALL saved history: sites, sensors, files, readings, runs,
               results, time gaps, result files, reports, reference documents.
               Numbering starts again at 1 (run #1, report #1, ...).
               Runs ONLY when @Confirm = 1 - with 0 (the default) nothing changes.

   The tables, views and procedures stay, so the app keeps working and saves
   again from run #1. To remove the tables themselves: 99_drop_history_objects.sql.
   All or nothing: if any step fails, everything is rolled back.
   Make a backup first if you may want the data back:
     BACKUP DATABASE PBI_Projects TO DISK = N'C:\download\PBI_Projects_before_reset.bak' WITH INIT;
   ============================================================================ */
USE PBI_Projects;
SET NOCOUNT ON;

DECLARE @Confirm BIT = 0;          -- 0 = only show the summary;  1 = DELETE ALL HISTORY DATA

-- 1. SUMMARY ------------------------------------------------------------------
SELECT t.[Table], t.[Rows], t.[What]
FROM (VALUES
    (1,  'ta.Site',              (SELECT COUNT_BIG(*) FROM ta.Site),              'sites'),
    (2,  'ta.Sensor',            (SELECT COUNT_BIG(*) FROM ta.Sensor),            'sensors / channels'),
    (3,  'ta.SourceFile',        (SELECT COUNT_BIG(*) FROM ta.SourceFile),        'uploaded / live source files'),
    (4,  'ta.RawReading',        (SELECT COUNT_BIG(*) FROM ta.RawReading),        'raw readings of the files'),
    (5,  'ta.AnalysisRun',       (SELECT COUNT_BIG(*) FROM ta.AnalysisRun),       'saved analysis runs'),
    (6,  'ta.AnalysisResult',    (SELECT COUNT_BIG(*) FROM ta.AnalysisResult),    'result rows of the runs'),
    (7,  'ta.TimeGap',           (SELECT COUNT_BIG(*) FROM ta.TimeGap),           'time gaps of the runs'),
    (8,  'ta.ResultFile',        (SELECT COUNT_BIG(*) FROM ta.ResultFile),        'result files (CSV) of the runs'),
    (9,  'ta.Report',            (SELECT COUNT_BIG(*) FROM ta.Report),            'saved reports (Word / Excel)'),
    (10, 'ta.ReferenceDocument', (SELECT COUNT_BIG(*) FROM ta.ReferenceDocument), 'reference documents'),
    (11, 'stg.RawReading',       (SELECT COUNT_BIG(*) FROM stg.RawReading),       'staging (normally empty)'),
    (12, 'stg.AnalysisResult',   (SELECT COUNT_BIG(*) FROM stg.AnalysisResult),   'staging (normally empty)')
) AS t (N, [Table], [Rows], [What])
ORDER BY t.N;

SELECT (SELECT COUNT_BIG(*) FROM ta.AnalysisRun)                                       AS [Runs],
       (SELECT COUNT_BIG(*) FROM ta.Report)                                            AS [Reports],
       (SELECT COUNT_BIG(*) FROM ta.AnalysisResult) + (SELECT COUNT_BIG(*) FROM ta.RawReading)
     + (SELECT COUNT_BIG(*) FROM ta.TimeGap)                                           AS [Reading rows],
       CAST((SELECT SUM(a.total_pages) * 8 / 1024.0
             FROM sys.tables tb
             JOIN sys.partitions p       ON p.object_id = tb.object_id
             JOIN sys.allocation_units a ON a.container_id = p.partition_id
             WHERE SCHEMA_NAME(tb.schema_id) IN ('ta', 'stg')) AS DECIMAL(12,1))       AS [Size MB];

-- 2. RESET --------------------------------------------------------------------
IF @Confirm <> 1
BEGIN
    PRINT 'Summary only - nothing deleted. To empty the history: set @Confirm = 1 and press F5 again.';
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    -- tables nothing points to: TRUNCATE (fast, numbering back to 1)
    TRUNCATE TABLE stg.AnalysisResult;
    TRUNCATE TABLE stg.RawReading;
    TRUNCATE TABLE ta.AnalysisResult;
    TRUNCATE TABLE ta.TimeGap;
    TRUNCATE TABLE ta.RawReading;

    -- tables other tables point to: DELETE, children before parents
    DELETE FROM ta.Report;
    DELETE FROM ta.ResultFile;
    DELETE FROM ta.AnalysisRun;
    DELETE FROM ta.ReferenceDocument;
    DELETE FROM ta.SourceFile;
    DELETE FROM ta.Sensor;
    DELETE FROM ta.Site;

    -- numbering starts again at 1 (only tables that have held rows: an unused table already starts at 1)
    DECLARE @t NVARCHAR(200);
    DECLARE ids CURSOR LOCAL FAST_FORWARD FOR
        SELECT v.t FROM (VALUES ('ta.Report'), ('ta.ResultFile'), ('ta.AnalysisRun'), ('ta.ReferenceDocument'),
                                ('ta.SourceFile'), ('ta.Sensor'), ('ta.Site')) AS v (t)
        JOIN sys.identity_columns AS ic ON ic.object_id = OBJECT_ID(v.t)
        WHERE ic.last_value IS NOT NULL;
    OPEN ids;
    FETCH NEXT FROM ids INTO @t;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        DBCC CHECKIDENT (@t, RESEED, 0) WITH NO_INFOMSGS;
        FETCH NEXT FROM ids INTO @t;
    END;
    CLOSE ids; DEALLOCATE ids;

    COMMIT TRANSACTION;
    PRINT 'History emptied - the next saved run is run #1.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    PRINT 'Nothing deleted - the reset was rolled back: ' + ERROR_MESSAGE();
    THROW;
END CATCH;

-- after the reset: every table should show 0
SELECT 'ta.Site' AS [Table], COUNT_BIG(*) AS [Rows] FROM ta.Site
UNION ALL SELECT 'ta.Sensor',            COUNT_BIG(*) FROM ta.Sensor
UNION ALL SELECT 'ta.SourceFile',        COUNT_BIG(*) FROM ta.SourceFile
UNION ALL SELECT 'ta.RawReading',        COUNT_BIG(*) FROM ta.RawReading
UNION ALL SELECT 'ta.AnalysisRun',       COUNT_BIG(*) FROM ta.AnalysisRun
UNION ALL SELECT 'ta.AnalysisResult',    COUNT_BIG(*) FROM ta.AnalysisResult
UNION ALL SELECT 'ta.TimeGap',           COUNT_BIG(*) FROM ta.TimeGap
UNION ALL SELECT 'ta.ResultFile',        COUNT_BIG(*) FROM ta.ResultFile
UNION ALL SELECT 'ta.Report',            COUNT_BIG(*) FROM ta.Report
UNION ALL SELECT 'ta.ReferenceDocument', COUNT_BIG(*) FROM ta.ReferenceDocument;
