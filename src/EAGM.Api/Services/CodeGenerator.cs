using System.Security.Cryptography;

namespace EAGM.Api.Services;

public static class CodeGenerator
{
    private const string Alphanumeric = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ1234567890";

    /// <summary>8-character vote code written to master.vote_code on registration.</summary>
    public static string VoteCode() => RandomString(8);

    /// <summary>8-character password generated for uploaded proxies/guests.</summary>
    public static string Password() => RandomString(8);

    private static string RandomString(int length) =>
        RandomNumberGenerator.GetString(Alphanumeric, length);
}
