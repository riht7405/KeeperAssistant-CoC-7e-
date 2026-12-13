using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Фаза 1.4: акторы с гибкими данными в JSON-колонках SQLite (решение №3 из
/// Architecture Review). Навыки, снаряжение и повествование переживают полный
/// цикл БД; точечные запросы по навыкам транслируются EF в json_extract.
/// </summary>
public class ActorJsonTests
{
    private static Actor MakeActor(Guid campaignId, Guid ownerId) => new()
    {
        CampaignId = campaignId,
        Type = Domain.Enums.ActorType.Pc,
        Name = "Арабелла Марш",
        PlayerId = ownerId,
        Stats = new ActorStats
        {
            Str = 50, Con = 55, Siz = 55, Dex = 60, App = 55, Int = 65, Pow = 55, Edu = 60,
            Hp = 11, Mp = 11, San = 55, Luck = 50
        },
        Skills = new ActorSkills
        {
            Entries =
            [
                new("Работа в библиотеке", 45),
                new("Оценка", 25),
                new("Первое свидание с безумцем", 60)
            ]
        },
        Gear = new ActorGear
        {
            Weapons = [new("Магнум .38", "1D10", "12 м", "персонаж знает, как стрелять")],
            Equipment = ["Блокнот", "Фонарь"],
            Abilities = ["Крепкие нервы"],
            Spells = ["Сонный порошок"],
            Conditions = ["Ранен"],
            Effects = ["Потеря рассудка: 1D3"]
        },
        Narrative = new ActorNarrative
        {
            Biography = "Куратор университетского архива, увлечённый историями о затонувших городах.",
            Ideology = "Знание спасёт"
        }
    };

    [Fact]
    public async Task Actor_FlexibleData_PersistThroughDatabaseRoundtrip()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        var campaign = new Campaign { Name = "Тень над Аркхэмом", OwnerId = owner.Id };
        campaign.Members.Add(new CampaignMember { UserId = owner.Id, Role = Domain.Enums.CampaignRole.Keeper });
        db.Context.Users.Add(owner);
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        db.Context.Actors.Add(MakeActor(campaign.Id, owner.Id));
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var reloaded = await db.Context.Actors.AsNoTracking().SingleAsync(a => a.Name == "Арабелла Марш");

        Assert.Equal(3, reloaded.Skills.Entries.Count);
        Assert.Equal(45, reloaded.Skills.Entries[0].Value);
        Assert.Equal("Оценка", reloaded.Skills.Entries[1].Name);
        Assert.Single(reloaded.Gear.Weapons);
        Assert.Equal("1D10", reloaded.Gear.Weapons[0].Damage);
        Assert.Equal(2, reloaded.Gear.Equipment.Count);
        Assert.Contains("Ранен", reloaded.Gear.Conditions);
        Assert.Equal("Знание спасёт", reloaded.Narrative.Ideology);
        Assert.Equal(11, reloaded.Stats.Hp);
        Assert.Equal(55, reloaded.Stats.San);
    }

    [Fact]
    public async Task Actor_UpdatingFlexibleFields_DoesNotRequireSchemaChange()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        var campaign = new Campaign { Name = "Морок над Инсмутом", OwnerId = owner.Id };
        db.Context.Users.Add(owner);
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        var actor = MakeActor(campaign.Id, owner.Id);
        db.Context.Actors.Add(actor);
        await db.Context.SaveChangesAsync();

        // Игрок во время игры: новое состояние и новый навык.
        actor.Gear.Conditions.Add("Без сознания");
        actor.Skills.Entries.Add(new ActorSkills.SkillEntry("Плавание", 35));
        actor.Stats.Hp = 6;
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var reloaded = await db.Context.Actors.AsNoTracking().SingleAsync(a => a.Id == actor.Id);
        Assert.Contains("Без сознания", reloaded.Gear.Conditions);
        Assert.Contains(reloaded.Skills.Entries, s => s.Name == "Плавание" && s.Value == 35);
        Assert.Equal(6, reloaded.Stats.Hp);
    }

    /// <summary>Точечный фильтр по элементу JSON-коллекции — EF транслирует в json_extract/jq.</summary>
    [Fact]
    public async Task Skills_AreQueryable_ThroughJson()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        var campaign = new Campaign { Name = "Хребты безумия", OwnerId = owner.Id };
        db.Context.Users.Add(owner);
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        db.Context.Actors.Add(MakeActor(campaign.Id, owner.Id));
        db.Context.Actors.Add(new Actor
        {
            CampaignId = campaign.Id,
            Type = Domain.Enums.ActorType.Monster,
            Name = "Гуль-могильщик",
            Skills = new ActorSkills { Entries = [new("Чтение следов", 45)] }
        });
        await db.Context.SaveChangesAsync();
        db.Context.ChangeTracker.Clear();

        var librarians = await db.Context.Actors
            .Where(a => a.Skills.Entries.Any(s => s.Name == "Работа в библиотеке"))
            .ToListAsync();

        var trackers = await db.Context.Actors
            .Where(a => a.Skills.Entries.Any(s => s.Name == "Чтение следов"))
            .ToListAsync();

        var single = Assert.Single(librarians);
        Assert.Equal("Арабелла Марш", single.Name);

        var monster = Assert.Single(trackers);
        Assert.Equal("Гуль-могильщик", monster.Name);
    }

    [Fact]
    public async Task DeletingCampaign_CascadesToActors()
    {
        using var db = new TestDb();

        var owner = new User { DisplayName = "Игорь Хранитель" };
        var campaign = new Campaign { Name = "Исчезновение", OwnerId = owner.Id };
        db.Context.Users.Add(owner);
        db.Context.Campaigns.Add(campaign);
        await db.Context.SaveChangesAsync();

        db.Context.Actors.Add(MakeActor(campaign.Id, owner.Id));
        await db.Context.SaveChangesAsync();

        var actorId = await db.Context.Actors.Select(a => a.Id).SingleAsync();

        await db.Context.Campaigns.Where(c => c.Id == campaign.Id).ExecuteDeleteAsync();

        Assert.False(await db.Context.Actors.AnyAsync(a => a.Id == actorId));
    }
}
