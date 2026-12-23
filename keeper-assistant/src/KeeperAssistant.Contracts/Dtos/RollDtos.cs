namespace KeeperAssistant.Contracts.Dtos;
// Вид/сложность/уровень успеха передаются строками (по согласованию с перечислениями Domain:
// RollKind, Difficulty, SuccessLevel, SanOutcome) — Contracts не зависит от Domain (правило слоёв).

// ── Фаза 2: движок бросков, предложения бросков, журнал (ТЗ п. 4.5–4.7, 2.1–2.8) ──

/// <summary>Снимок vitals актора для событий журнала (до/после) — поддержка отката (ТЗ п. 2.8).</summary>
public sealed record VitalsSnapshotDto(int Hp, int Mp, int San, int Luck, IReadOnlyList<string> Conditions);

/// <summary>Раскладка броска d100: единицы, кости десятков, выбранная десятка.</summary>
public sealed record PercentileBreakdownDto(int Units, IReadOnlyList<int> Tens, int ChosenTens, int Value);

/// <summary>Бросок d100 с уровнем успеха (проверка навыка/характеристики/удачи/рассудка).</summary>
public sealed record RollDto(
    Guid Id,
    Guid CampaignId,
    Guid AuthorId,
    string? AuthorName,
    Guid? ActorId,
    string? ActorName,
    string Kind,
    string? TargetName,
    int? TargetValue,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    string? Expression,
    int RolledValue,
    PercentileBreakdownDto? Percentile,
    string? FormulaBreakdown,
    string? SuccessLevel,
    bool TaskSuccess,
    bool Hidden,
    int LuckSpent,
    bool Pushed,
    Guid? PushOfRollId,
    Guid? OpposedGroupId,
    int? OpposedSide,
    string? Reason,
    Guid? SuggestionId,
    int? SanLossApplied,
    string? SanOutcome,
    int? DamageApplied,
    DateTimeOffset CreatedAt);

/// <summary>Событие журнала об изменении vitals (потеря рассудка, урон, удача) с поддержкой отката.</summary>
public sealed record VitalsEventDto(
    Guid EventId,
    Guid ActorId,
    string ActorName,
    string Cause,
    VitalsSnapshotDto Before,
    VitalsSnapshotDto After,
    int? SanLoss,
    string? SanOutcome,
    int? DamageApplied,
    int? Armor,
    bool MajorWound,
    bool InstantDeath,
    Guid? IntCheckRollId,
    int? TemporaryInsanityHours,
    bool CanUndo,
    bool Undone,
    DateTimeOffset CreatedAt);

/// <summary>Событие журнала о предложении броска.</summary>
public sealed record SuggestionJournalDto(
    Guid SuggestionId,
    Guid ActorId,
    string ActorName,
    string Action,
    string TargetName,
    string? Reason,
    DateTimeOffset CreatedAt);

/// <summary>Элемент журнала кампании (ТЗ п. 4.7): бросок, изменение vitals или предложение.</summary>
public sealed record JournalEntryDto(
    Guid EventId,
    string Kind,
    DateTimeOffset CreatedAt,
    Guid? AuthorId,
    RollDto? Roll,
    VitalsEventDto? Vitals,
    SuggestionJournalDto? Suggestion);

/// <summary>Параметры фильтрации журнала (ТЗ п. 2.5: по актору, типу, автору).</summary>
public sealed record JournalFilterDto(Guid? ActorId, string? Kind, Guid? AuthorId, int Take);

/// <summary>Активное предложение броска — карточка у игрока (ТЗ п. 4.6). Kind = "Sanity"
/// — SAN-предложение: без сложности/модификаторов, потери «успех/провал» из сценария.</summary>
public sealed record SuggestionDto(
    Guid Id,
    Guid CampaignId,
    Guid ActorId,
    string ActorName,
    string ActorType,
    Guid? TargetUserId,
    string? TargetUserName,
    string TargetName,
    int TargetValue,
    string Kind,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    string SuccessLoss,
    string FailLoss,
    string? Reason,
    bool Hidden,
    string Status,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    Guid? RollId);

/// <summary>Создание предложения (ТЗ п. 4.6). TargetKey "san" — SAN-предложение:
/// SuccessLoss/FailLoss — выражения потери «1/1d6»; сложность и модификаторы игнорируются.</summary>
public sealed record CreateSuggestionRequest(
    Guid ActorId,
    string TargetKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    Guid? TargetUserId,
    string? Reason,
    bool Hidden,
    int? ExpiresInMinutes,
    string? SuccessLoss = null,
    string? FailLoss = null);

public sealed record UpdateSuggestionRequest(
    string? TargetKey,
    string? Difficulty,
    int? BonusDice,
    int? PenaltyDice,
    Guid? TargetUserId,
    string? Reason,
    bool? Hidden,
    int? ExpiresInMinutes);

/// <summary>Исполнение предложения: игрок нажал «Бросить» (ТЗ п. 4.6). LuckToSpend — готовность
/// потратить удачу до броска (ТЗ п. 4.6 «До броска игрок может добавить трату удачи»).</summary>
public sealed record ExecuteSuggestionRequest(int LuckToSpend);

/// <summary>Прямая проверка Хранителя (публичная или скрытая, ТЗ п. 4.5).</summary>
public sealed record RollCheckRequest(
    Guid ActorId,
    string TargetKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    bool Hidden,
    string? Reason);

/// <summary>Самостоятельный бросок игрока (ТЗ п. 4.6: при разрешении в настройках).</summary>
public sealed record SelfRollRequest(
    Guid ActorId,
    string TargetKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    string? Reason,
    int LuckToSpend);

/// <summary>Проверка Рассудка (ТЗ п. 4.5): выражение потери «1/1d6» — успех/провал.</summary>
public sealed record SanRollRequest(Guid ActorId, string SuccessLoss, string FailLoss, string? Reason);

/// <summary>Бросок урона (ТЗ п. 4.5): формула с БкУ, броня цели, применение к актору.</summary>
public sealed record DamageRollRequest(
    Guid? AttackerActorId,
    string Expression,
    int Armor,
    Guid? TargetActorId,
    bool Apply,
    string? Reason);

/// <summary>Встречный бросок (ТЗ п. 4.5): две стороны — актор + цель проверки.</summary>
public sealed record OpposedRollRequest(
    Guid ActorIdA,
    string TargetKeyA,
    int BonusDiceA,
    int PenaltyDiceA,
    Guid ActorIdB,
    string TargetKeyB,
    int BonusDiceB,
    int PenaltyDiceB,
    string? Reason);

/// <summary>Свободный бросок (ТЗ п. 4.5): произвольная формула («2d6+3», «1d10+db»).</summary>
public sealed record FreeRollRequest(Guid? ActorId, string Expression, bool Hidden, string? Reason);

// ── Компактные ответы API бросков: достаточно для тостов и офлайн-очереди,
//    полная картина берётся из журнала (rollsChanged → GET /journal) ──

public sealed record RollOutcomeDto(
    Guid RollId,
    string? SuccessLevel,
    int LuckSpent);

public sealed record SanOutcomeDto(
    Guid RollId,
    int RolledValue,
    int? SanLoss,
    string? Outcome,
    string? SuccessLevel);

public sealed record DamageOutcomeDto(
    Guid RollId,
    int Damage,
    int? Applied);

public sealed record OpposedOutcomeDto(
    IReadOnlyList<Guid> Rolls,
    int WinnerSide,
    bool Draw);

public sealed record LuckOutcomeDto(
    Guid RollId,
    int LuckSpent,
    string? SuccessLevel);
