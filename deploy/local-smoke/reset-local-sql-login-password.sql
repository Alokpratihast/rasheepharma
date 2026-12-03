/*
   Run only on the local SQL Express instance (127.0.0.1,1433) in SSMS
   using an administrator login. This changes the password for this exact
   SQL login and may affect any local app that already uses it.

   Replace the placeholder with a new strong local-only password. If it
   contains a single quote, double that quote inside this SQL literal.
   Do not save or commit the edited query after running it.
*/
IF SUSER_ID(N'rasheepharma_smoke') IS NULL
    THROW 51000, 'Login rasheepharma_smoke does not exist on this SQL Server.', 1;
GO

ALTER LOGIN [rasheepharma_smoke]
    WITH PASSWORD = N'REPLACE_WITH_A_NEW_LOCAL_ONLY_PASSWORD';
GO
