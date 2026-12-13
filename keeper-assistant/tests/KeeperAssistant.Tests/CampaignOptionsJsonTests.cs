using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace KeeperAssistant.Tests;

/// <summary>
/// Архитектурное решение №3 (Architecture Review): гибкие данные в JSON-колонке SQLite.
/// Проверяем, что настройки кампании корректно сериализуются, читаются и изменяются
/// без изменения схемы таблицы.
/// </summary>
public class CampaignOptionsJsonTests
{
    private static CampaignOptions Custom() => new()
    {
        Edition = "7e",
        Mortality = "lethal",
        LuckEnabled = false,
        AllowPlayerSelfRolls = false,
        ShareSheetsBetweenPlayers = true,
        Visibility = "byLink",
        Theme = "dark"
    };

    [Fact]
    public async Task Options_PersistThroughDatabaseRoundtrip()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        db.Context.Users.Add(owner);
        await db.Context.SaveChangesAsync();

        var campaign = new Campaign
        {
            Name = "Хребты безумия",
            OwnerId = owner.Id,
            Options = Custom()
        };
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        db.Context.ChangeTracker.Clear();

        var reloaded = await db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaign.Id);
        var options = reloaded.Options;

        Assert.Equal("lethal", options.Mortality);
        Assert.False(options.LuckEnabled);
        Assert.False(options.AllowPlayerSelfRolls);
        Assert.True(options.ShareSheetsBetweenPlayers);
        Assert.Equal("byLink", options.Visibility);
    }

    [Fact]
    public async Task Options_UpdateWithoutSchemaChange()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        db.Context.Users.Add(owner);
        await db.Context.SaveChangesAsync();

        var campaign = new Campaign { Name = "Морок над Инсмутом", OwnerId = owner.Id };
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        db.Context.ChangeTracker.Clear();

        var loaded = await db.Context.Campaigns.SingleAsync(c => c.Id == campaign.Id);
        loaded.Options.Mortality = "cinematic";
        loaded.Options.Visibility = "byLink";
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var reloaded = await db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaign.Id);
        Assert.Equal("cinematic", reloaded.Options.Mortality);
        Assert.Equal("byLink", reloaded.Options.Visibility);
        Assert.Equal("7e", reloaded.Options.Edition);
    }

    [Fact]
    public void Options_HaveSensibleDefaults()
    {
        var options = new CampaignOptions();

        Assert.Equal("7e", options.Edition);
        Assert.Equal("standard", options.Mortality);
        Assert.True(options.LuckEnabled);
        Assert.True(options.AllowPlayerSelfRolls);
        Assert.False(options.ShareSheetsBetweenPlayers);
        Assert.Equal("private", options.Visibility);
        Assert.Equal("dark", options.Theme);
    }
}
