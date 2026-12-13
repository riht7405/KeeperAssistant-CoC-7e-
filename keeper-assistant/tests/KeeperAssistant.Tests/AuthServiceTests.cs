using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;

namespace KeeperAssistant.Tests;

public class AuthServiceTests
{
    private static AuthService CreateService(TestDb db) => new(
        db.Factory,
        new PasswordHasher<User>(),
        NullLogger<AuthService>.Instance);

    [Fact]
    public async Task Register_CreatesUser_WithPbkdf2Hash()
    {
        using var db = new TestDb();
        var service = CreateService(db);

        var result = await service.RegisterAsync("Keeper@Example.ru", "richard-upham-1928", "Игорь Хранитель");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.User);
        Assert.Equal("keeper@example.ru", result.User!.Email);
        Assert.False(result.User.IsGuest);
        Assert.NotNull(result.User.PasswordHash);
        Assert.DoesNotContain("richard-upham-1928", result.User.PasswordHash, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Register_RejectsWeakPassword_AndInvalidEmail()
    {
        using var db = new TestDb();
        var service = CreateService(db);

        Assert.Equal("weak_password", (await service.RegisterAsync("a@b.ru", "short", "Игорь")).ErrorCode);
        Assert.Equal("invalid_email", (await service.RegisterAsync("не-email", "длинный-пароль-123", "Игорь")).ErrorCode);
        Assert.Equal("invalid_name", (await service.RegisterAsync("a@b.ru", "длинный-пароль-123", "Я")).ErrorCode);
    }

    [Fact]
    public async Task Register_DuplicateEmail_Fails()
    {
        using var db = new TestDb();
        var service = CreateService(db);

        await service.RegisterAsync("a@b.ru", "длинный-пароль-123", "Первый");
        var second = await service.RegisterAsync("A@B.ru", "другой-пароль-123", "Второй");

        Assert.Equal("email_taken", second.ErrorCode);
    }

    [Fact]
    public async Task ValidateCredentials_VerifiesPassword()
    {
        using var db = new TestDb();
        var service = CreateService(db);

        await service.RegisterAsync("a@b.ru", "верный-пароль", "Игорь");

        Assert.NotNull(await service.ValidateCredentialsAsync("A@B.RU", "верный-пароль"));
        Assert.Null(await service.ValidateCredentialsAsync("a@b.ru", "неверный"));
        Assert.Null(await service.ValidateCredentialsAsync("нет@такого.ру", "верный-пароль"));
    }

    [Fact]
    public async Task GuestAccounts_HaveNoEmailOrPassword()
    {
        using var db = new TestDb();
        var service = CreateService(db);

        var guest = await service.CreateGuestAsync("Игрок Полина");

        Assert.True(guest.Succeeded);
        Assert.True(guest.User!.IsGuest);
        Assert.Null(guest.User.Email);
        Assert.Null(guest.User.PasswordHash);
    }
}
