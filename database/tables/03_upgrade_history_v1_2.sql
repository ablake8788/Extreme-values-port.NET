/* ============================================================================
   03_upgrade_history_v1_2.sql
   Upgrades the report history tables in PBI_Projects from version 1.1 to 1.2:

     ta.Sensor          SensorExternalId (SensorID), SensorCategory, SensorLocation,
                        NetworkId, Customer, Address  - files that stack several
                        sites / sensors (e.g. La-Z-Boy_Jensen_Beach_...xlsx)
                        Unique: Site + Channel + SensorID (was Site + Channel), so two
                        sensors with the same channel at one site are kept apart.
     ta.AnalysisRun     FiltersJson (step 2 choices), OutsideColumn
     stg/ta.RawReading  OutsideTempText / OutsideTemperature
     stg/ta.AnalysisResult  OutsideTemperature (the red line and the gap in reports)

   Each step is its own batch and PRINTs what it did. Safe to run again.
   Existing runs keep working (new columns are NULL for them).
   THEN run database\tables\titanium_analytics_history.sql once more to refresh
   the load procedures and views (they read / write the new columns).
   Needs version 1.1 first (02_upgrade_history_v1_1.sql) on a 1.0 database.
   ============================================================================ */
USE PBI_Projects;
GO
PRINT CONCAT('Database: ', DB_NAME(), '   login: ', SUSER_SNAME());
GO
IF COL_LENGTH(N'ta.AnalysisResult', N'TimeGap_min') IS NULL
    RAISERROR('This database is older than 1.1 - run 02_upgrade_history_v1_1.sql first.', 16, 1);
GO
IF COL_LENGTH(N'ta.Sensor', N'SensorExternalId') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD SensorExternalId NVARCHAR(64) NULL;          -- the file's SensorID
    PRINT 'Added ta.Sensor.SensorExternalId';
END
ELSE PRINT 'ta.Sensor.SensorExternalId already there';
GO
IF COL_LENGTH(N'ta.Sensor', N'SensorCategory') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD SensorCategory NVARCHAR(100) NULL;          -- SensorCategory column
    PRINT 'Added ta.Sensor.SensorCategory';
END
ELSE PRINT 'ta.Sensor.SensorCategory already there';
GO
IF COL_LENGTH(N'ta.Sensor', N'SensorLocation') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD SensorLocation NVARCHAR(300) NULL;          -- Sensor location column
    PRINT 'Added ta.Sensor.SensorLocation';
END
ELSE PRINT 'ta.Sensor.SensorLocation already there';
GO
IF COL_LENGTH(N'ta.Sensor', N'NetworkId') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD NetworkId NVARCHAR(64) NULL;          -- Network Id column
    PRINT 'Added ta.Sensor.NetworkId';
END
ELSE PRINT 'ta.Sensor.NetworkId already there';
GO
IF COL_LENGTH(N'ta.Sensor', N'Customer') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD Customer NVARCHAR(150) NULL;          -- Customer column
    PRINT 'Added ta.Sensor.Customer';
END
ELSE PRINT 'ta.Sensor.Customer already there';
GO
IF COL_LENGTH(N'ta.Sensor', N'Address') IS NULL
BEGIN
    ALTER TABLE ta.Sensor ADD Address NVARCHAR(300) NULL;          -- Address column
    PRINT 'Added ta.Sensor.Address';
END
ELSE PRINT 'ta.Sensor.Address already there';
GO
IF COL_LENGTH(N'ta.AnalysisRun', N'FiltersJson') IS NULL
BEGIN
    ALTER TABLE ta.AnalysisRun ADD FiltersJson NVARCHAR(MAX) NULL;          -- step 2 choices (JSON)
    PRINT 'Added ta.AnalysisRun.FiltersJson';
END
ELSE PRINT 'ta.AnalysisRun.FiltersJson already there';
GO
IF COL_LENGTH(N'ta.AnalysisRun', N'OutsideColumn') IS NULL
BEGIN
    ALTER TABLE ta.AnalysisRun ADD OutsideColumn NVARCHAR(150) NULL;          -- name of the outside temperature column
    PRINT 'Added ta.AnalysisRun.OutsideColumn';
END
ELSE PRINT 'ta.AnalysisRun.OutsideColumn already there';
GO
IF COL_LENGTH(N'stg.RawReading', N'OutsideTempText') IS NULL
BEGIN
    ALTER TABLE stg.RawReading ADD OutsideTempText NVARCHAR(40) NULL;          -- outside temperature as text
    PRINT 'Added stg.RawReading.OutsideTempText';
END
ELSE PRINT 'stg.RawReading.OutsideTempText already there';
GO
IF COL_LENGTH(N'ta.RawReading', N'OutsideTemperature') IS NULL
BEGIN
    ALTER TABLE ta.RawReading ADD OutsideTemperature DECIMAL(12,4) NULL;          -- outside temperature per reading
    PRINT 'Added ta.RawReading.OutsideTemperature';
END
ELSE PRINT 'ta.RawReading.OutsideTemperature already there';
GO
IF COL_LENGTH(N'stg.AnalysisResult', N'OutsideTemperature') IS NULL
BEGIN
    ALTER TABLE stg.AnalysisResult ADD OutsideTemperature NVARCHAR(40) NULL;          -- outside temperature as text
    PRINT 'Added stg.AnalysisResult.OutsideTemperature';
END
ELSE PRINT 'stg.AnalysisResult.OutsideTemperature already there';
GO
IF COL_LENGTH(N'ta.AnalysisResult', N'OutsideTemperature') IS NULL
BEGIN
    ALTER TABLE ta.AnalysisResult ADD OutsideTemperature FLOAT NULL;          -- outside temperature per result row (red line)
    PRINT 'Added ta.AnalysisResult.OutsideTemperature';
END
ELSE PRINT 'ta.AnalysisResult.OutsideTemperature already there';
GO
IF OBJECT_ID(N'ta.CK_Run_Filters', N'C') IS NULL
BEGIN
    ALTER TABLE ta.AnalysisRun ADD CONSTRAINT CK_Run_Filters CHECK (FiltersJson IS NULL OR ISJSON(FiltersJson) = 1);
    PRINT 'Added check CK_Run_Filters';
END
GO
IF OBJECT_ID(N'ta.UQ_Sensor_Channel', N'UQ') IS NOT NULL
BEGIN
    ALTER TABLE ta.Sensor DROP CONSTRAINT UQ_Sensor_Channel;
    PRINT 'Dropped UQ_Sensor_Channel (Site + Channel)';
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Sensor_Channel_External' AND object_id = OBJECT_ID(N'ta.Sensor'))
BEGIN
    CREATE UNIQUE INDEX UX_Sensor_Channel_External ON ta.Sensor (SiteId, ChannelName, SensorExternalId);
    PRINT 'Added unique index UX_Sensor_Channel_External (Site + Channel + SensorID)';
END
ELSE PRINT 'UX_Sensor_Channel_External already there';
GO

/* Back-fill: runs saved before 1.2 kept the SensorID only inside SummaryJson */
UPDATE se SET SensorExternalId = x.SensorID
FROM ta.Sensor AS se
CROSS APPLY (SELECT TOP (1) JSON_VALUE(ar.SummaryJson, '$.series[0].sensor_id') AS SensorID
             FROM ta.AnalysisRun AS ar
             WHERE ar.SensorId = se.SensorId AND ISJSON(ar.SummaryJson) = 1
               AND JSON_VALUE(ar.SummaryJson, '$.series[0].sensor_id') IS NOT NULL
             ORDER BY ar.AnalysisRunId DESC) AS x
WHERE se.SensorExternalId IS NULL
  AND NOT EXISTS (SELECT 1 FROM ta.Sensor AS o           -- never break the unique index
                  WHERE o.SiteId = se.SiteId AND o.ChannelName = se.ChannelName
                    AND o.SensorExternalId = x.SensorID AND o.SensorId <> se.SensorId);
PRINT CONCAT('SensorID copied to ', @@ROWCOUNT, ' existing sensor(s)');
GO

/* Check: no NULL in this row = 1.2 is in place. Next: re-run titanium_analytics_history.sql */
SELECT DB_NAME()                                              AS [database],
       COL_LENGTH('ta.Sensor', 'SensorExternalId')            AS SensorExternalId,
       COL_LENGTH('ta.Sensor', 'Customer')                    AS Customer,
       COL_LENGTH('ta.AnalysisRun', 'OutsideColumn')          AS OutsideColumn,
       COL_LENGTH('ta.RawReading', 'OutsideTemperature')      AS RawOutsideTemperature,
       COL_LENGTH('ta.AnalysisResult', 'OutsideTemperature')  AS ResultOutsideTemperature;
GO
