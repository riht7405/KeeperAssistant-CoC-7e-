using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KeeperAssistant.Tests;

public class CampaignAndInviteServiceTests
{
    private static (CampaignService Campaigns, InviteService Invites) CreateServices(TestDb db)
    {
        var hasher = new PasswordHasher<User>();
        return (
            new CampaignService(db.Factory, hasher, NullLogger<CampaignService>.Instance),
            new InviteService(db.Factory, hasher, NullLogger<InviteService>.Instance));
    }

    private async Task<(Guid OwnerId, Campaign Campaign)> CreateCampaignAsync(TestDb db, CampaignService campaigns)
    {
        var owner = new User { Email = $"owner-{Guid.NewGuid():N}@local", DisplayName = "Игорь Хранитель" };
        db.Context.Users.Add(owner);
        await db.Context.SaveChangesAsync();

        var created = await campaigns.CreateAsync(owner.Id, "Тень над Аркхэмом", "Расследование в Аркхэме", "1920-е");
        Assert.True(created.Succeeded);
        return (owner.Id, created.Campaign!);
    }

    [Fact]
    public async Task Create_MakesOwnerKeeper()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var members = await campaigns.ListMembersAsync(campaign.Id);
        var owner = members.Single(m => m.UserId == ownerId);

        Assert.Equal(CampaignRole.Keeper, owner.Role);
        Assert.Equal(CampaignStatus.Active, campaign.Status);
        Assert.Equal("7e", campaign.Options.Edition);
    }

    [Fact]
    public async Task ListForUser_ReturnsCampaignsWithRole()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var list = await campaigns.ListForUserAsync(ownerId);

        var pair = Assert.Single(list);
        Assert.Equal(campaign.Id, pair.Campaign.Id);
        Assert.Equal(CampaignRole.Keeper, pair.Role);
    }

    [Fact]
    public async Task Archive_HidesFromListButRestores()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        Assert.True(await campaigns.SetStatusAsync(campaign.Id, ownerId, CampaignStatus.Archived));

        // Список остаётся (фильтрация по статусу — на клиенте), статус сменился.
        var archived = (await campaigns.ListForUserAsync(ownerId)).Single().Campaign;
        Assert.Equal(CampaignStatus.Archived, archived.Status);

        Assert.True(await campaigns.SetStatusAsync(campaign.Id, ownerId, CampaignStatus.Active));
        Assert.Equal(CampaignStatus.Active, (await campaigns.ListForUserAsync(ownerId)).Single().Campaign.Status);
    }

    [Fact]
    public async Task StatusChange_OnlyByOwner()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (_, campaign) = await CreateCampaignAsync(db, campaigns);

        Assert.False(await campaigns.SetStatusAsync(campaign.Id, Guid.NewGuid(), CampaignStatus.Archived));
        Assert.False(await campaigns.DeleteAsync(campaign.Id, Guid.NewGuid()));
        Assert.Equal(CampaignStatus.Active, (await db.Context.Campaigns.SingleAsync(c => c.Id == campaign.Id)).Status);
    }

    [Fact]
    public async Task Delete_RemovesCampaignAndMembers()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        Assert.True(await campaigns.DeleteAsync(campaign.Id, ownerId));
        Assert.Empty(db.Context.Campaigns);
        Assert.Empty(db.Context.CampaignMembers);
    }

    // ── Приглашения ──

    [Fact]
    public void GenerateToken_Is43CharsUrlSafe()
    {
        var token = InviteService.GenerateToken();

        Assert.Equal(43, token.Length);
        Assert.DoesNotContain("/", token);
        Assert.DoesNotContain("+", token);
        Assert.DoesNotContain("=", token);
        Assert.NotEqual(InviteService.GenerateToken(), token);
    }

    [Fact]
    public async Task Invite_Creation_RequiresKeeper()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (_, campaign) = await CreateCampaignAsync(db, campaigns);

        var stranger = new User { DisplayName = "Чужой" };
        db.Context.Users.Add(stranger);
        await db.Context.SaveChangesAsync();

        Assert.Equal("forbidden", (await invites.CreateAsync(campaign.Id, stranger.Id, CampaignRole.Player, 7)).ErrorCode);

        var created = await invites.CreateAsync(campaign.Id, (await campaigns.ListMembersAsync(campaign.Id)).Single().UserId, CampaignRole.Player, 7);
        Assert.True(created.Succeeded);
    }

    [Fact]
    public async Task JoinByToken_AddsPlayer_AndIsIdempotent()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;

        var player = new User { DisplayName = "Полина" };
        db.Context.Users.Add(player);
        await db.Context.SaveChangesAsync();

        var join = await invites.JoinAsync(player.Id, invite.Token, null);
        Assert.True(join.Succeeded);
        Assert.False(join.AlreadyMember);
        Assert.Equal(CampaignRole.Player, join.Role);

        var second = await invites.JoinAsync(player.Id, invite.Token, null);
        Assert.True(second.Succeeded);
        Assert.True(second.AlreadyMember);

        Assert.Equal(2, (await campaigns.ListMembersAsync(campaign.Id)).Count);
    }

    [Fact]
    public async Task Join_InvalidOrRevokedToken_Fails()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;

        Assert.Equal("invite_not_found", (await invites.PrecheckAsync("bad-token", null)).ErrorCode);
        Assert.Equal("invite_not_found", (await invites.PrecheckAsync(null, null)).ErrorCode);

        await invites.RevokeAsync(campaign.Id, invite.Id, ownerId);
        Assert.Equal("invite_revoked", (await invites.PrecheckAsync(invite.Token, null)).ErrorCode);
    }

    [Fact]
    public async Task Join_ExpiredToken_Fails()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        // Срок в прошлом — создаём приглашение напрямую, чтобы не зависеть от часов.
        var invite = new CampaignInvite
        {
            CampaignId = campaign.Id,
            Token = InviteService.GenerateToken(),
            Role = CampaignRole.Player,
            CreatedByUserId = ownerId,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        db.Context.CampaignInvites.Add(invite);
        await db.Context.SaveChangesAsync();

        Assert.Equal("invite_expired", (await invites.PrecheckAsync(invite.Token, null)).ErrorCode);
    }

    [Fact]
    public async Task Join_ArchivedCampaign_Fails()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);
        await campaigns.SetStatusAsync(campaign.Id, ownerId, CampaignStatus.Archived);

        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;

        Assert.Equal("campaign_inactive", (await invites.PrecheckAsync(invite.Token, null)).ErrorCode);
    }

    [Fact]
    public async Task Join_WithAccessPassword_RequiresCorrectPassword()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var hasher = new PasswordHasher<User>();
        var loaded = await db.Context.Campaigns.SingleAsync(c => c.Id == campaign.Id);
        loaded.AccessPasswordHash = hasher.HashPassword(new User(), "стук-три-раза");
        await db.Context.SaveChangesAsync();

        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;

        var noPassword = await invites.PrecheckAsync(invite.Token, null);
        Assert.True(noPassword.NeedsPassword);

        Assert.Equal("bad_password", (await invites.PrecheckAsync(invite.Token, "не то")).ErrorCode);
        Assert.True((await invites.PrecheckAsync(invite.Token, "стук-три-раза")).Succeeded);
    }

    // ── Пароль доступа из редактирования кампании (ТЗ п. 4.1) ──

    [Fact]
    public async Task Update_SetsAccessPassword_AndJoinRequiresIt()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        // Хранитель задаёт пароль в настройках кампании.
        var (updated, error) = await campaigns.UpdateAsync(
            campaign.Id, ownerId, null, null, null, null, "стук-три-раза");
        Assert.Null(error);
        Assert.NotNull(updated!.AccessPasswordHash);

        // Ссылка уже созданная продолжает работать, но вход требует пароль.
        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;

        Assert.True((await invites.PrecheckAsync(invite.Token, null)).NeedsPassword);
        Assert.Equal("bad_password", (await invites.PrecheckAsync(invite.Token, "не то")).ErrorCode);
        Assert.True((await invites.PrecheckAsync(invite.Token, "стук-три-раза")).Succeeded);
    }

    [Fact]
    public async Task Update_EmptyAccessPassword_RemovesIt()
    {
        using var db = new TestDb();
        var (campaigns, invites) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        await campaigns.UpdateAsync(campaign.Id, ownerId, null, null, null, null, "пароль");
        await campaigns.UpdateAsync(campaign.Id, ownerId, null, null, null, null, "");

        var reloaded = await db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaign.Id);
        Assert.Null(reloaded.AccessPasswordHash);

        // Вход по ссылке снова без пароля.
        var invite = (await invites.CreateAsync(campaign.Id, ownerId, CampaignRole.Player, null)).Invite!;
        Assert.True((await invites.PrecheckAsync(invite.Token, null)).Succeeded);
    }

    [Fact]
    public async Task Update_NullAccessPassword_KeepsExistingHash()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var (_, error) = await campaigns.UpdateAsync(campaign.Id, ownerId, "Новое название", null, null, null, "пароль");
        Assert.Null(error);
        var withPassword = await db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaign.Id);
        var hash = withPassword.AccessPasswordHash;

        // Обычное редактирование без пароля (AccessPassword = null) не трогает хеш.
        await campaigns.UpdateAsync(campaign.Id, ownerId, "Ещё название", null, null, null, null);
        var reloaded = await db.Context.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaign.Id);
        Assert.Equal(hash, reloaded.AccessPasswordHash);
    }

    [Fact]
    public async Task Update_WithTooLongPassword_IsRejected()
    {
        using var db = new TestDb();
        var (campaigns, _) = CreateServices(db);
        var (ownerId, campaign) = await CreateCampaignAsync(db, campaigns);

        var (_, error) = await campaigns.UpdateAsync(
            campaign.Id, ownerId, null, null, null, null, new string('п', 129));
        Assert.Equal("invalid_password", error);
    }
}
