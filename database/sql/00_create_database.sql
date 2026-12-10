/* ============================================================================
   00_create_database.sql - a NEW, empty report history database
   Extreme & Change Analytics Lab (Titanium Analytics)

   Run first on a fresh SQL Server (2016 or newer, Express is fine).
   Creates the database PBI_Projects if it is not there and makes sure its
   compatibility level is at least 130 (SQL Server 2016) - the history tables
   use ISJSON / JSON_VALUE, which need 130+.
   Safe to run again: an existing database is left as it is (only a too-low
   compatibility level is raised).
   Another name? Change PBI_Projects here AND in the USE line at the top of
   every other history script.

   Next: database\sql\01_create_schemas.sql
   ============================================================================ */
USE master;
GO
IF DB_ID(N'PBI_Projects') IS NULL
BEGIN
    CREATE DATABASE PBI_Projects;          -- files in the instance's default data / log folders
    PRINT 'Created database PBI_Projects';
END
ELSE PRINT 'Database PBI_Projects already there - not changed';
GO
IF (SELECT compatibility_level FROM sys.databases WHERE name = N'PBI_Projects') < 130
BEGIN
    ALTER DATABASE PBI_Projects SET COMPATIBILITY_LEVEL = 130;
    PRINT 'Compatibility level raised to 130 (JSON functions)';
END
GO
/* Check: one row, compatibility_level 130 or higher, state ONLINE */
SELECT name, compatibility_level, state_desc, recovery_model_desc,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(20)) AS sql_server_version
FROM sys.databases WHERE name = N'PBI_Projects';
GO
