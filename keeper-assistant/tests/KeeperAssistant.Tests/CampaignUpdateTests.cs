using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Фаза 1.1–1.2: редактирование кампании Хранителем (название, описание, сеттинг,
/// настройки CampaignOptions, пароль доступа) и проверка прав: не-Хранителю отказ.
/// </summary>
public class CampaignUpdateTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly CampaignService _campaigns;

    private readonly Guid _keeperId;
    private readonly Guid _playerId;
    private readonly Guid _campaignId;

    public CampaignUpdateTests()
    {
        _campaigns = new CampaignService(
            _db.Factory, new PasswordHasher<User>(), NullLogger<CampaignService>.Instance);

        var keeper = new User { DisplayName = "Игорь Хранитель", Email = "keeper@example.com" };
        var player = new User { DisplayName = "Вера Игрок" };
        _db.Context.Users.AddRange(keeper, player);
        _db.Context.SaveChanges();

        var created = _campaigns.CreateAsync(keeper.Id, "Тень над Аркхэмом", null, "1920-е").GetAwaiter().GetResult();
        _campaignId = created.Campaign!.Id;
        _keeperId = keeper.Id;

        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = _campaignId, UserId = player.Id, Role = CampaignRole.Player });
        _db.Context.SaveChanges();
        _playerId = player.Id;
    }

    [Fact]
    public async Task Keeper_UpdatesNameDescriptionSetting()
    {
        var (campaign, error) = await _campaigns.UpdateAsync(
            _campaignId, _keeperId, "Тень над Аркхэмом — expanded", "Редакция сценария", "современность", null);

        Assert.Null(error);
        Assert.Equal("Тень над Аркхэмом — expanded", campaign!.Name);
        Assert.Equal("Редакция сценария", campaign.Description);
        Assert.Equal("современность", campaign.Setting);
    }

    [Fact]
    public async Task Keeper_UpdatesOptions()
    {
        var options = new CampaignOptions
        {
            Edition = "7e",
            Mortality = "cinematic",
            LuckEnabled = false,
            AllowPlayerSelfRolls = false,
            ShareSheetsBetweenPlayers = true,
            Visibility = "byLink",
            Theme = "dark"
        };

        var (_, error) = await _campaigns.UpdateAsync(_campaignId, _keeperId, null, null, null, options);

        Assert.Null(error);
        var reloaded = await _db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == _campaignId);
        Assert.Equal("cinematic", reloaded.Options.Mortality);
        Assert.False(reloaded.Options.LuckEnabled);
        Assert.True(reloaded.Options.ShareSheetsBetweenPlayers);
        Assert.Equal("byLink", reloaded.Options.Visibility);
    }

    [Theory]
    [InlineData("apocalyptic", "invalid_mortality")]
    [InlineData("everyone", "invalid_visibility")]
    [InlineData("neon", "invalid_theme")]
    public async Task Update_WithInvalidOptionValue_IsRejected(string value, string expectedCode)
    {
        var options = expectedCode switch
        {
            "invalid_mortality" => new CampaignOptions { Mortality = value },
            "invalid_visibility" => new CampaignOptions { Visibility = value },
            _ => new CampaignOptions { Theme = value }
        };

        var (_, error) = await _campaigns.UpdateAsync(_campaignId, _keeperId, null, null, null, options);

        Assert.Equal(expectedCode, error);
    }

    [Fact]
    public async Task Player_CannotUpdateCampaign()
    {
        var (_, error) = await _campaigns.UpdateAsync(_campaignId, _playerId, "Захват кампании", null, null, null);
        Assert.Equal("forbidden", error);
    }

    [Fact]
    public async Task Update_WithInvalidName_IsRejected()
    {
        var (_, error) = await _campaigns.UpdateAsync(_campaignId, _keeperId, new string('ж', 129), null, null, null);
        Assert.Equal("invalid_name", error);
    }

    [Fact]
    public async Task Update_EmptyDescription_ClearsIt()
    {
        await _campaigns.UpdateAsync(_campaignId, _keeperId, null, "Краткое описание", null, null);

        var (campaign, error) = await _campaigns.UpdateAsync(_campaignId, _keeperId, null, "", null, null);

        Assert.Null(error);
        Assert.Null(campaign!.Description);
    }

    public void Dispose() => _db.Dispose();
}
