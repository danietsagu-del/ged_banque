-- Plan 3.2: READ_COMMITTED_SNAPSHOT is a database setting, not a migration. Run once on the production database, by a SQL
-- administrator, in a maintenance window (it needs the database free of other connections; ROLLBACK IMMEDIATE disconnects them):
--   sqlcmd -S <server> -E -v DatabaseName="ged_banque" -i scripts/enable-rcsi.sql
-- The application relies on it (readers never block writers); the readiness check refuses a database without it.
ALTER DATABASE [$(DatabaseName)] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
SELECT name, is_read_committed_snapshot_on FROM sys.databases WHERE name = N'$(DatabaseName)';
