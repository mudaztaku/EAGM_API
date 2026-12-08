using System.ComponentModel.DataAnnotations;

namespace EAGM.Api.Models;

public sealed record LoginRequest([Required] string Username, [Required] string Password);

public sealed record LoginResponse(
    string Token,
    string TokenType,
    UserProfile User);

public sealed record UserProfile(
    long Id,
    string Username,
    string? FullName,
    string Role,
    string? Email,
    string? Mobile,
    string? Shareholder,
    string? NationalId,
    string? Department);

public sealed record LoginFailure(string Message, int? AttemptsRemaining = null, bool MustChangePassword = false);

public sealed record ChangePasswordRequest(
    [Required] string Username,
    [Required] string OldPassword,
    [Required] string NewPassword,
    [Required] string ConfirmPassword);

/// <summary>
/// UserType: "Shareholder", "Non-Shareholder" or "Proxy" (the options on the old SignUp page).
/// Shareholders give ShareholderNumber; the others give FullNames and Company.
/// </summary>
public sealed record SignUpRequest(
    [Required] string UserType,
    [Required] string PreferredUsername,
    [Required] string Password,
    [Required] string ConfirmPassword,
    [Required] string IdNumber,
    [Required] string Email,
    string? MobileNumber,
    string? ShareholderNumber,
    string? FullNames,
    string? Company,
    string? Location);
