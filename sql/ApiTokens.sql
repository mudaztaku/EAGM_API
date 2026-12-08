-- Creates the ApiTokens table used by the API (run once against EAGM_Zim).
-- POST /api/auth/login inserts a row; every other request is authenticated by looking its token up here.
-- POST /api/auth/logout deletes the row; changing or resetting a password, or locking the user, deletes all of the user's rows.
IF OBJECT_ID(N'dbo.ApiTokens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ApiTokens (
        Id       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ApiTokens PRIMARY KEY,
        Username NVARCHAR(500) NOT NULL,
        Token    NVARCHAR(200) NOT NULL CONSTRAINT UQ_ApiTokens_Token UNIQUE
    );
    CREATE INDEX IX_ApiTokens_Username ON dbo.ApiTokens (Username);
END
GO

-- Find the user a token belongs to:
-- SELECT u.* FROM dbo.ApiTokens t JOIN dbo.UserManageMent u ON u.UserId = t.Username WHERE t.Token = @Token;
