TRUNCATE TABLE StagingImports;
UPDATE Accounts SET StatusCode = 0;
ALTER TABLE Accounts DROP COLUMN LegacyCode;
