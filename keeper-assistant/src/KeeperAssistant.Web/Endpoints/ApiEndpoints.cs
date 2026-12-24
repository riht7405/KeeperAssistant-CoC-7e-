using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using KeeperAssistant.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace KeeperAssistant.Web.Endpoints;

/// <summary>
/// Прикладной API для WASM-клиента (cookie-аутентификация + заголовок X-XSRF-TOKEN).
/// Чтение — GET; изменения — POST с валидацией антифоргери-токена по заголовку.
/// </summary>
public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        // Публичные (без авторизации).
        app.MapGet("/api/health", HealthAsync);
        app.MapGet("/api/auth/me", MeAsync);

        var group = app.MapGroup("/api").RequireAuthorization();

        group.MapGet("/campaigns", GetCampaignsAsync);
        group.MapPost("/campaigns", CreateCampaignAsync);
        group.MapGet("/campaigns/{id:guid}", GetCampaignAsync);
        group.MapPost("/campaigns/{id:guid}/update", UpdateCampaignAsync);
        group.MapPost("/campaigns/{id:guid}/archive", ArchiveAsync);
        group.MapPost("/campaigns/{id:guid}/restore", RestoreAsync);
        group.MapPost("/campaigns/{id:guid}/delete", DeleteAsync);
        group.MapGet("/campaigns/{id:guid}/invites", GetInvitesAsync);
        group.MapPost("/campaigns/{id:guid}/invites", CreateInviteAsync);
        group.MapPost("/campaigns/{id:guid}/invites/{inviteId:guid}/revoke", RevokeInviteAsync);

        return app;
    }

    private static Guid? GetUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>Гостевой аккаунт (вход по ссылке) не создаёт кампании — только зарегистрированные Хранители.</summary>
    private static bool IsGuest(ClaimsPrincipal user) => user.HasClaim("guest", "1");

    /// <summary>Валидация антифоргери-токена для изменяющих вызовов. null — проверка пройдена.</summary>
    private static async Task<string?> ValidateAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return "invalid_xsrf";
        }
    }

    private static IResult Error(int status, string code) => Results.Json(new ApiErrorDto(code), statusCode: status);

    private static CampaignSummaryDto ToSummary(Campaign campaign, CampaignRole role) => new(
        campaign.Id, campaign.Name, campaign.Description, campaign.Setting,
        role.ToString(), campaign.Status.ToString(), campaign.CreatedAt, campaign.UpdatedAt);

    // ── Публичные ──

    private static async Task<IResult> HealthAsync(IDbContextFactory<AppDbContext> dbFactory)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("SELECT 1;");
            return Results.Json(new
            {
                status = "ok",
                database = true,
                version = $"v{typeof(ApiEndpoints).Assembly.GetName().Version?.ToString(3)}",
                time = DateTimeOffset.UtcNow
            });
        }
        catch (Exception ex)
        {
            return Results.Json(new { status = "degraded", database = false, error = ex.Message });
        }
    }

    private static IResult MeAsync(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return Results.Json(UserInfoDto.Anonymous);
        }

        return Results.Json(new UserInfoDto(
            user.FindFirstValue(ClaimTypes.NameIdentifier),
            user.Identity.Name,
            user.HasClaim("guest", "1")));
    }

    // ── Кампании ──

    private static async Task<IResult> GetCampaignsAsync(
        ClaimsPrincipal user, CampaignService campaigns)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var list = await campaigns.ListForUserAsync(userId.Value);
        return Results.Json(list.Select(pair => ToSummary(pair.Campaign, pair.Role)).ToList());
    }

    private static async Task<IResult> CreateCampaignAsync(
        HttpContext http, ClaimsPrincipal user, CampaignService campaigns,
        IAntiforgery antiforgery, CreateCampaignRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");
        if (IsGuest(user)) return Error(403, "forbidden");

        var result = await campaigns.CreateAsync(userId.Value, request.Name, request.Description, request.Setting);
        if (!result.Succeeded) return Error(400, result.ErrorCode!);

        return Results.Json(ToSummary(result.Campaign!, CampaignRole.Keeper));
    }

    private static async Task<IResult> GetCampaignAsync(
        Guid id, ClaimsPrincipal user, CampaignService campaigns, InviteService invites)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await campaigns.GetForUserAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var (campaign, role) = access.Value;
        var members = await campaigns.ListMembersAsync(id);

        var memberDtos = members.Select(m => new MemberDto(
            m.UserId, m.User.DisplayName, m.Role.ToString(), m.User.IsGuest, m.JoinedAt)).ToList();

        // Ссылки-приглашения видит только Хранитель.
        List<InviteDto>? inviteDtos = null;
        if (role == CampaignRole.Keeper)
        {
            var list = await invites.ListActiveAsync(id, userId.Value);
            inviteDtos = list.Select(ToInviteDto).ToList();
        }

        var detail = new CampaignDetailDto(
            campaign.Id, campaign.Name, campaign.Description, campaign.Setting,
            role.ToString(), campaign.Status.ToString(), campaign.Options.Visibility,
            new CampaignOptionsDto(
                campaign.Options.Edition,
                campaign.Options.Mortality,
                campaign.Options.LuckEnabled,
                campaign.Options.AllowPlayerSelfRolls,
                campaign.Options.ShareSheetsBetweenPlayers,
                campaign.Options.Visibility,
                campaign.Options.Theme,
                campaign.Options.AllowPlayerCanvasEdits),
            campaign.CreatedAt, campaign.UpdatedAt, memberDtos, inviteDtos,
            campaign.AccessPasswordHash is not null);

        return Results.Json(detail);
    }

    /// <summary>Редактирование кампании и настроек — только Хранитель-владелец (ТЗ п. 1.1, 4.1).
    /// После сохранения участники получают campaignChanged и перечитывают данные без перезахода.</summary>
    private static async Task<IResult> UpdateCampaignAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CampaignService campaigns,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CampaignEditRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        CampaignOptions? options = null;
        if (request.Options is { } dto)
        {
            options = new CampaignOptions
            {
                Edition = dto.Edition,
                Mortality = dto.Mortality,
                LuckEnabled = dto.LuckEnabled,
                AllowPlayerSelfRolls = dto.AllowPlayerSelfRolls,
                ShareSheetsBetweenPlayers = dto.ShareSheetsBetweenPlayers,
                Visibility = dto.Visibility,
                Theme = dto.Theme,
                AllowPlayerCanvasEdits = dto.AllowPlayerCanvasEdits
            };
        }

        var (campaign, errorCode) = await campaigns.UpdateAsync(
            id, userId.Value, request.Name, request.Description, request.Setting, options,
            request.AccessPassword);

        if (campaign is null) return Error(400, errorCode!);

        await broadcaster.CampaignChangedAsync(id);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> ArchiveAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CampaignService campaigns, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        return await campaigns.SetStatusAsync(id, userId.Value, CampaignStatus.Archived)
            ? Results.Json(new { ok = true })
            : Error(403, "forbidden");
    }

    private static async Task<IResult> RestoreAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CampaignService campaigns, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        return await campaigns.SetStatusAsync(id, userId.Value, CampaignStatus.Active)
            ? Results.Json(new { ok = true })
            : Error(403, "forbidden");
    }

    private static async Task<IResult> DeleteAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CampaignService campaigns, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        return await campaigns.DeleteAsync(id, userId.Value)
            ? Results.Json(new { ok = true })
            : Error(403, "forbidden");
    }

    // ── Приглашения ──

    private static async Task<IResult> GetInvitesAsync(
        Guid id, ClaimsPrincipal user, InviteService invites)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var list = await invites.ListActiveAsync(id, userId.Value);
        return Results.Json(list.Select(ToInviteDto).ToList());
    }

    private static async Task<IResult> CreateInviteAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, InviteService invites,
        IAntiforgery antiforgery, CreateInviteRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var role = request.Role?.Trim() switch
        {
            "Player" => CampaignRole.Player,
            "Observer" => CampaignRole.Observer,
            _ => (CampaignRole?)null
        };
        if (role is null) return Error(400, "invalid_role");

        var result = await invites.CreateAsync(id, userId.Value, role.Value, request.ExpiresInDays);
        if (!result.Succeeded) return Error(result.ErrorCode == "forbidden" ? 403 : 400, result.ErrorCode!);

        return Results.Json(ToInviteDto(result.Invite!));
    }

    private static async Task<IResult> RevokeInviteAsync(
        HttpContext http, Guid id, Guid inviteId, ClaimsPrincipal user,
        InviteService invites, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        return await invites.RevokeAsync(id, inviteId, userId.Value)
            ? Results.Json(new { ok = true })
            : Error(403, "forbidden");
    }

    private static InviteDto ToInviteDto(CampaignInvite invite) => new(
        invite.Id, invite.Token, invite.Role.ToString(), invite.CreatedAt, invite.ExpiresAt, invite.Revoked);
}
