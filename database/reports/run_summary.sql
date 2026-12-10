/* ============================================================================
   run_summary.sql - one saved analysis run at a glance
   Extreme & Change Analytics Lab (Titanium Analytics), history database PBI_Projects

   For the run saved with "Save to history" ("Saved to the history database
   as run #N") it shows:
     1. the run      file, sensor, period, settings, counts, status (ta.vw_RunHistory)
     2. by state     how many readings are Normal / Extreme / Persistent / ...
     3. the readings of one period (e.g. the rows of an extreme_data_..._p1.xlsx page)
     4. time gaps    readings removed by Max time gap in this run (ta.TimeGap)

   Set @RunId (and @From / @To for section 3), then F5. Read only.
   Full export with all 31 columns of the file: extreme_data_export.sql.
   ============================================================================ */
USE PBI_Projects;

DECLARE @RunId INT       = 2;                       -- the saved run
DECLARE @From  DATETIME2 = '2025-02-01 16:48:00';   -- period for section 3
DECLARE @To    DATETIME2 = '2025-02-11 22:00:00';   -- (to = last reading + 1 minute)

-- 1. the run: file, sensor, period, settings, counts
SELECT * FROM ta.vw_RunHistory WHERE AnalysisRunId = @RunId;

-- 2. readings by state
SELECT [State], COUNT(*) AS Readings
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId
GROUP BY [State]
ORDER BY Readings DESC;

-- 3. the readings of the period (e.g. your _p1.xlsx page: 2025-02-01 16:48 to 2025-02-11 21:59)
SELECT ReadingTime AS [Timestamp], Value, MovingAverage, RollingStdDev, UpperLimit, LowerLimit, ZScore,
       ExtremeFlag, ExtremeDirection, [State], PersistenceCount, ROC, ROC_ZScore, AbnormalChangeFlag,
       MaterialChangeFlag, MaterialityScore, TimeGap_min, DayNight AS [Day/Night]
FROM ta.AnalysisResult
WHERE AnalysisRunId = @RunId
  AND ReadingTime >= @From
  AND ReadingTime <  @To
ORDER BY ReadingTime;

-- 4. readings removed by Max time gap in this run
SELECT * FROM ta.TimeGap WHERE AnalysisRunId = @RunId ORDER BY GapNumber;
