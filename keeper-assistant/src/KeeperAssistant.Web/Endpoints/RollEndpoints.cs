using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Antiforgery;
using System.Security.Claims;

namespace KeeperAssistant.Web.Endpoints;

/// <summary>
/// API движка бросков (ТЗ п. 4.5–4.7, Фаза 2): проверки Хранителя, самостоятельные броски
/// игроков, предложения бросков («Бросить» у игрока), SAN/урон/встречные/свободные броски,
/// трата Удачи, бросок с риском, журнал с фильтрами и откат vitals (п. 2.8).
/// Очистка по ролям выполняется в RollService: скрытые броски не раскрывают значений,
/// журнал для игрока не содержит скрытых чисел (ТЗ п. 7).
/// </summary>
public static class RollEndpoints
{
    public static IEndpointRouteBuilder MapRollEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").RequireAuthorization();

        // Журнал и предложения.
        group.MapGet("/campaigns/{id:guid}/journal", ListJournalAsync);
        group.MapGet("/campaigns/{id:guid}/suggestions", ListSuggestionsAsync);

        // Броски.
        group.MapPost("/campaigns/{id:guid}/rolls/check", RollCheckAsync);
        group.MapPost("/campaigns/{id:guid}/rolls/self", SelfRollAsync);
        group.MapPost("/campaigns/{id:guid}/rolls/free", FreeRollAsync);
        group.MapPost("/campaigns/{id:guid}/rolls/sanity", RollSanityAsync);
        group.MapPost("/campaigns/{id:guid}/rolls/damage", RollDamageAsync);
        group.MapPost("/campaigns/{id:guid}/rolls/opposed", RollOpposedAsync);

        // Последействия броска.
        group.MapPost("/rolls/{id:guid}/luck", SpendLuckAsync);
        group.MapPost("/rolls/{id:guid}/push", PushRollAsync);

        // Предложения бросков.
        group.MapPost("/campaigns/{id:guid}/suggestions", CreateSuggestionAsync);
        group.MapPost("/suggestions/{id:guid}/update", UpdateSuggestionAsync);
        group.MapPost("/suggestions/{id:guid}/cancel", CancelSuggestionAsync);
        group.MapPost("/suggestions/{id:guid}/execute", ExecuteSuggestionAsync);

        // Откат изменений vitals (ТЗ п. 2.8).
        group.MapPost("/journal/{id:guid}/undo", UndoVitalsAsync);

        return app;
    }

    private static Guid? GetUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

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

    private static IResult RollResult(DiceRoll? roll) => roll is null
        ? Error(400, "unknown")
        : Results.Json(new { rollId = roll.Id, successLevel = roll.SuccessLevelValue?.ToString(), luckSpent = roll.LuckSpent });

    private static async Task<IResult> ListJournalAsync(
        Guid id, ClaimsPrincipal user, RollService rolls,
        Guid? actorId, string? kind, Guid? authorId, int take = 100)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var entries = await rolls.ListJournalAsync(id, userId.Value, actorId, kind, authorId, take);
        return Results.Json(entries);
    }

    private static async Task<IResult> ListSuggestionsAsync(
        Guid id, ClaimsPrincipal user, RollService rolls, CampaignService campaigns, AuthService auth)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await campaigns.GetForUserAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var suggestions = await rolls.ListSuggestionsForUserAsync(id, userId.Value);

        // Имена акторов и адресатов для карточек (ТЗ п. 4.6).
        var actorIds = suggestions.Select(s => s.ActorId).Distinct().ToList();
        var userIds = suggestions.Where(s => s.TargetUserId is { }).Select(s => s.TargetUserId!.Value).Distinct().ToList();

        List<Domain.Entities.Actor> actors = [];
        Dictionary<Guid, string> targetNames = [];
        if (actorIds.Count > 0)
        {
            actors = await campaigns.ListActorsByIdsAsync(id, actorIds);
        }

        if (userIds.Count > 0)
        {
            foreach (var uid in userIds)
            {
                var found = await auth.FindByIdAsync(uid);
                if (found is not null) targetNames[uid] = found.DisplayName;
            }
        }

        var actorMap = actors.ToDictionary(a => a.Id);
        var dtos = suggestions.Select(s =>
        {
            actorMap.TryGetValue(s.ActorId, out var actor);
            return new SuggestionDto(
                s.Id, s.CampaignId, s.ActorId,
                actor?.Name ?? s.TargetName,
                actor?.Type.ToString() ?? "Npc",
                s.TargetUserId,
                s.TargetUserId is { } tuid ? targetNames.GetValueOrDefault(tuid) : null,
                s.TargetName, s.TargetValue,
                s.Kind.ToString(), s.Difficulty.ToString(),
                s.BonusDice, s.PenaltyDice, s.SuccessLoss, s.FailLoss,
                s.Reason, s.Hidden,
                s.Status.ToString(), s.ExpiresAt, s.CreatedAt, s.RollId);
        }).ToList();

        return Results.Json(dtos);
    }

    private static async Task<IResult> RollCheckAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, RollCheckRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.RollCheckAsync(
            id, userId.Value, request.ActorId, request.TargetKey, request.Difficulty,
            request.BonusDice, request.PenaltyDice, request.Hidden, request.Reason);

        return error is null
            ? RollResult(roll)
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> SelfRollAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, SelfRollRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.SelfRollAsync(
            id, userId.Value, request.ActorId, request.TargetKey, request.Difficulty,
            request.BonusDice, request.PenaltyDice, request.Reason, request.LuckToSpend);

        return error is null
            ? RollResult(roll)
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> FreeRollAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, FreeRollRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.FreeRollAsync(
            id, userId.Value, request.ActorId, request.Expression, request.Hidden, request.Reason);

        return error is null
            ? RollResult(roll)
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> RollSanityAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, SanRollRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.RollSanityAsync(
            id, userId.Value, request.ActorId, request.SuccessLoss, request.FailLoss, request.Reason);

        return error is null
            ? Results.Json(new
            {
                rollId = roll!.Id,
                rolledValue = roll.RolledValue,
                sanLoss = roll.SanLossApplied,
                outcome = roll.SanOutcomeValue.ToString(),
                successLevel = roll.SuccessLevelValue?.ToString()
            })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> RollDamageAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, DamageRollRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.RollDamageAsync(
            id, userId.Value, request.AttackerActorId, request.Expression,
            request.Armor, request.TargetActorId, request.Apply, request.Reason);

        return error is null
            ? Results.Json(new { rollId = roll!.Id, damage = roll.RolledValue, applied = roll.DamageApplied })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> RollOpposedAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, OpposedRollRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (rollsList, winner, draw, error) = await rolls.RollOpposedAsync(
            id, userId.Value,
            request.ActorIdA, request.TargetKeyA, request.BonusDiceA, request.PenaltyDiceA,
            request.ActorIdB, request.TargetKeyB, request.BonusDiceB, request.PenaltyDiceB,
            request.Reason);

        return error is null
            ? Results.Json(new { rolls = rollsList.Select(r => r.Id), winnerSide = winner, draw })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> SpendLuckAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.SpendLuckAsync(id, userId.Value);
        return error is null
            ? Results.Json(new { rollId = roll!.Id, luckSpent = roll.LuckSpent, successLevel = roll.SuccessLevelValue?.ToString() })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, "not_enough_luck" => 409, _ => 400 }, error);
    }

    private static async Task<IResult> PushRollAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.PushRollAsync(id, userId.Value);
        return error is null
            ? RollResult(roll)
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> CreateSuggestionAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, CreateSuggestionRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var input = new CreateSuggestionInput(
            request.ActorId, request.TargetKey, request.Difficulty,
            request.BonusDice, request.PenaltyDice, request.TargetUserId,
            request.Reason, request.Hidden, request.ExpiresInMinutes,
            request.SuccessLoss, request.FailLoss);

        var (suggestion, error) = await rolls.CreateSuggestionAsync(id, userId.Value, input);
        return error is null
            ? Results.Json(new { suggestionId = suggestion!.Id })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> UpdateSuggestionAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, UpdateSuggestionRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var input = new UpdateSuggestionInput(
            request.TargetKey, request.Difficulty, request.BonusDice, request.PenaltyDice,
            request.TargetUserId, request.Reason, request.Hidden, request.ExpiresInMinutes);

        var error = await rolls.UpdateSuggestionAsync(id, userId.Value, input);
        return error is null
            ? Results.Json(new { ok = true })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> CancelSuggestionAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var error = await rolls.CancelSuggestionAsync(id, userId.Value);
        return error is null
            ? Results.Json(new { ok = true })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> ExecuteSuggestionAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls,
        IAntiforgery antiforgery, ExecuteSuggestionRequest? request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var (roll, error) = await rolls.ExecuteSuggestionAsync(id, userId.Value, request?.LuckToSpend ?? 0);
        return error is null
            ? RollResult(roll)
            : Error(error switch { "forbidden" => 403, "not_found" => 404, _ => 400 }, error);
    }

    private static async Task<IResult> UndoVitalsAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, RollService rolls, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var error = await rolls.UndoVitalsAsync(id, userId.Value);
        return error is null
            ? Results.Json(new { ok = true })
            : Error(error switch { "forbidden" => 403, "not_found" => 404, "cannot_undo" => 409, _ => 400 }, error);
    }
}
