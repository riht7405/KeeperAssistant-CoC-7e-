using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Net.Mail;

namespace KeeperAssistant.Infrastructure.Services;

public sealed record AuthResult(User? User, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static AuthResult Ok(User user) => new(user, null);

    public static AuthResult Fail(string code) => new(null, code);
}

/// <summary>
/// Локальная аутентификация (ТЗ п. 0.4): регистрация и вход по email + пароль (PBKDF2)
/// и создание гостевых аккаунтов для входа по ссылке-приглашению без регистрации.
/// </summary>
public sealed class AuthService(
    IDbContextFactory<AppDbContext> dbFactory,
    IPasswordHasher<User> passwordHasher,
    ILogger<AuthService> logger)
{
    public async Task<AuthResult> RegisterAsync(string? email, string? password, string? displayName)
    {
        email = NormalizeEmail(email);
        displayName = displayName?.Trim();

        if (!IsValidEmail(email)) return AuthResult.Fail("invalid_email");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8) return AuthResult.Fail("weak_password");
        if (!IsValidDisplayName(displayName, out _)) return AuthResult.Fail("invalid_name");

        await using var db = await dbFactory.CreateDbContextAsync();

        if (await db.Users.AnyAsync(u => u.Email == email)) return AuthResult.Fail("email_taken");

        var user = new User
        {
            Email = email,
            DisplayName = displayName!,
            PasswordHash = passwordHasher.HashPassword(new User(), password!)
        };

        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Гонка на уникальном индексе email.
            return AuthResult.Fail("email_taken");
        }

        logger.LogInformation("Зарегистрирован пользователь {Email}", email);
        return AuthResult.Ok(user);
    }

    public async Task<User?> ValidateCredentialsAsync(string? email, string? password)
    {
        email = NormalizeEmail(email);
        if (email is null || string.IsNullOrEmpty(password)) return null;

        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email && !u.IsGuest);
        if (user?.PasswordHash is null) return null;

        var result = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed) return null;

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = passwordHasher.HashPassword(user, password);
            await db.SaveChangesAsync();
        }

        return user;
    }

    public async Task<AuthResult> CreateGuestAsync(string? displayName)
    {
        if (!IsValidDisplayName(displayName?.Trim(), out var normalized)) return AuthResult.Fail("invalid_name");

        await using var db = await dbFactory.CreateDbContextAsync();
        var user = new User { DisplayName = normalized, IsGuest = true };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        logger.LogInformation("Создан гостевой аккаунт {UserId}", user.Id);
        return AuthResult.Ok(user);
    }

    public async Task<User?> FindByIdAsync(Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
    }

    /// <summary>Удаление неудачного гостя (когда вход по ссылке не состоялся). Гостевые аккаунты не владеют кампаниями.</summary>
    public async Task DeleteUserAsync(Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsGuest);
        if (user is null) return;
        db.Users.Remove(user);
        await db.SaveChangesAsync();
    }

    private static string? NormalizeEmail(string? email)
    {
        var trimmed = email?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 254) return null;
        return trimmed;
    }

    private static bool IsValidEmail(string? email)
    {
        if (email is null) return false;
        try
        {
            var address = new MailAddress(email);
            return string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidDisplayName(string? displayName, out string normalized)
    {
        normalized = displayName?.Trim() ?? "";
        return normalized.Length is >= 2 and <= 64;
    }
}
