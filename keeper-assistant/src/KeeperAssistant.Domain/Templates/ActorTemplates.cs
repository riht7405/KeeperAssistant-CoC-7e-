using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;

namespace KeeperAssistant.Domain.Templates;

/// <summary>
/// Шаблон актора (ТЗ п. 4.4, 1.7): типовые NPC и монстры доступны из коробки,
/// сыщик — заготовка листа. Описания и статблоки оригинальные, механика и названия
/// навыков — по «Зов Ктулху. Книга Хранителя» (Hobby World, 7-я ред.):
/// боевые навыки группируются как «Ближний бой (драка)» и «Стрельба (…)»,
/// у чудовищ РАС не отслеживается («РАС –»), Удача не используется.
/// </summary>
public sealed record ActorTemplate(
    string Id,
    string Title,
    ActorType Type,
    string Blurb,
    ActorStats Stats,
    IReadOnlyList<ActorSkills.SkillEntry> Skills,
    ActorGear Gear,
    bool LuckEnabled = true);

/// <summary>Штатные шаблоны приложения. Домашние шаблоны Хранителя — Фаза 8.</summary>
public static class ActorTemplates
{
    public static IReadOnlyList<ActorTemplate> All { get; } =
    [
        new("blank", "Пустой лист", ActorType.Pc,
            "Чистый лист сыщика: характеристики заполняются вручную или броском 3d6×5; Удача тоже бросается (3d6×5).",
            Zero(ActorType.Pc), [], new ActorGear()),

        new("investigator", "Начинающий сыщик", ActorType.Pc,
            "Обыватель с врождённым любопытством: характеристики 3d6×5, навыки на базовых значениях листа персонажа.",
            Builder().Str(50).Con(55).Siz(55).Dex(60).App(55).Int(65).Pow(55).Edu(60).Build(),
            [
                new("Ближний бой (драка)", 25),
                new("Внимание", 25),
                new("Первая помощь", 30),
                new("Психология", 10),
                new("Работа в библиотеке", 20),
                new("Слух", 20)
            ],
            new ActorGear()),

        new("cultist", "Культист", ActorType.Npc,
            "Рядовой служитель скрытого культа: фанатичная вера и жертвенный нож.",
            Builder().Str(45).Con(50).Siz(55).Dex(50).App(45).Int(60).Pow(60).Edu(45).Build(),
            [
                new("Ближний бой (драка)", 40),
                new("Мифы Ктулху", 5),
                new("Оккультизм", 10),
                new("Скрытность", 35),
                new("Слух", 30)
            ],
            new ActorGear
            {
                Weapons = [new("Жертвенный нож", "1D4")],
                Equipment = ["Ряса с капюшоном", "Символ культа"],
                Effects = ["Фанатик: не сдаётся, пока не падёт"]
            }),

        new("thug", "Громила на службе культа", ActorType.Npc,
            "Наёмный кулак: ломает двери и запугивает свидетелей.",
            Builder().Str(70).Con(65).Siz(70).Dex(45).App(35).Int(40).Pow(40).Edu(30).Build(),
            [
                new("Ближний бой (драка)", 50),
                new("Запугивание", 45),
                new("Вождение", 20)
            ],
            new ActorGear
            {
                Weapons = [new("Бита", "1D8")],
                Equipment = ["Кастет (1D3)", "Верёвка (3 м)"]
            }),

        new("madman", "Опасный безумец", ActorType.Npc,
            "Свидетель запретного, разум которого треснул: рассудок почти исчерпан, припадки ярости и дёрганая настороженность.",
            Builder().Str(50).Con(55).Siz(50).Dex(40).App(30).Int(55).Pow(65).Edu(50).San(12).Build(),
            [
                new("Ближний бой (драка)", 35),
                new("Скрытность", 40),
                new("Слух", 35)
            ],
            new ActorGear
            {
                Weapons = [new("Перочинный нож", "1D4")],
                Conditions = ["Безумен"],
                Effects = ["Припадки безумия: внезапные вспышки ярости"]
            }),

        new("ghoul", "Гуль", ActorType.Monster,
            "Падальщик с кладбищенским чутьём: когти, укус и жуткая живучесть.",
            Builder().Str(65).Con(70).Siz(55).Dex(60).App(10).Int(40).Pow(45).Edu(0).San(0).Build(),
            [
                new("Ближний бой (драка)", 40),
                new("Прыжки", 35),
                new("Скрытность", 40),
                new("Чтение следов", 45)
            ],
            new ActorGear
            {
                Weapons = [new("Когти", "1D3"), new("Укус", "1D6")],
                Abilities = ["Живучесть: восстанавливает по 2 ПЗ за раунд, пока пожирает падаль"],
                Effects = ["Потеря рассудка: 0/1D3 у увидевшего гуля"]
            },
            LuckEnabled: false),

        new("shambler", "Тварь из-за граней", ActorType.Monster,
            "Крупная древняя тварь с холодными щупальцами, пробравшаяся сквозь тонкие места мира.",
            Builder().Str(80).Con(80).Siz(90).Dex(55).App(0).Int(70).Pow(85).Edu(0).San(0).Build(),
            [
                new("Ближний бой (драка)", 45),
                new("Скрытность", 30)
            ],
            new ActorGear
            {
                Weapons = [new("Холодные щупальца", "1D6 + БкУ")],
                Abilities = ["Полуосязаемость: обычное оружие малоэффективно"],
                Effects = ["Потеря рассудка: 0/1D6 у увидевшего тварь"]
            },
            LuckEnabled: false)
    ];

    public static ActorTemplate? Find(string? templateId) =>
        string.IsNullOrWhiteSpace(templateId) ? null : All.FirstOrDefault(t => t.Id == templateId.Trim().ToLowerInvariant());

    private static ActorStats Zero(ActorType type) => new();

    private static ActorStatsBuilder Builder() => new();

    /// <summary>Плавный конструктор характеристик для декларативного описания шаблонов.</summary>
    private sealed class ActorStatsBuilder
    {
        private readonly ActorStats _stats = new();
        private int? _sanOverride;

        public ActorStatsBuilder Str(int v) { _stats.Str = v; return this; }
        public ActorStatsBuilder Con(int v) { _stats.Con = v; return this; }
        public ActorStatsBuilder Siz(int v) { _stats.Siz = v; return this; }
        public ActorStatsBuilder Dex(int v) { _stats.Dex = v; return this; }
        public ActorStatsBuilder App(int v) { _stats.App = v; return this; }
        public ActorStatsBuilder Int(int v) { _stats.Int = v; return this; }
        public ActorStatsBuilder Pow(int v) { _stats.Pow = v; return this; }
        public ActorStatsBuilder Edu(int v) { _stats.Edu = v; return this; }

        /// <summary>Явный стартовый Рассудок: пониженный для безумцев, 0 для чудовищ («РАС –»).</summary>
        public ActorStatsBuilder San(int v) { _sanOverride = v; return this; }

        public ActorStats Build()
        {
            _stats.Hp = Rules.DerivedRules.MaxHp(_stats.Con, _stats.Siz);
            _stats.Mp = Rules.DerivedRules.MaxMp(_stats.Pow);
            // По правилам издания РАС при создании равен МОЩ; шаблон может переопределить.
            _stats.San = _sanOverride ?? Rules.DerivedRules.StartingSan(_stats.Pow);
            _stats.Luck = 50;
            return _stats;
        }
    }
}
