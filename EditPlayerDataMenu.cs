using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using BTD_Mod_Helper;
using BTD_Mod_Helper.Api;
using BTD_Mod_Helper.Api.Components;
using BTD_Mod_Helper.Api.Enums;
using BTD_Mod_Helper.Extensions;
using EditPlayerData.UI;
using EditPlayerData.Utils;
using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Data;
using Il2CppAssets.Scripts.Data.Badges;
using Il2CppAssets.Scripts.Data.Boss;
using Il2CppAssets.Scripts.Data.Feats;
using Il2CppAssets.Scripts.Data.Legends;
using Il2CppAssets.Scripts.Data.Store;
using Il2CppAssets.Scripts.Models;
using Il2CppAssets.Scripts.Models.Artifacts;
using Il2CppAssets.Scripts.Models.Profile;
using Il2CppAssets.Scripts.Models.Store;
using Il2CppAssets.Scripts.Models.Store.Loot;
using Il2CppAssets.Scripts.Unity;
using Il2CppAssets.Scripts.Unity.Menu;
using Il2CppAssets.Scripts.Unity.Player;
using Il2CppAssets.Scripts.Unity.UI_New.Achievements;
using Il2CppAssets.Scripts.Unity.UI_New.ChallengeEditor;
using Il2CppAssets.Scripts.Unity.UI_New.InGame;
using Il2CppAssets.Scripts.Unity.UI_New.Legends;
using Il2CppAssets.Scripts.Unity.UI_New.Popups;
using Il2CppAssets.Scripts.Utils;
using Il2CppInterop.Runtime;
using Il2CppNinjaKiwi.Common;
using Il2CppNinjaKiwi.Localization;
using Il2CppSystem.Linq;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Action = System.Action;
using Enum = System.Enum;
using Object = Il2CppSystem.Object;

namespace EditPlayerData;

public class EditPlayerDataMenu : ModGameMenu<ContentBrowser>
{
    private static readonly Dictionary<string, List<PlayerDataSetting>> Settings = new()
    {
        {
            "General", new List<PlayerDataSetting>
            {
                new PurchasePlayerDataSetting("Unlocked Double Cash", VanillaSprites.DoubleCashModeShop,
                    "btd6_doublecashmode", LootFrom.iap),
                new PurchasePlayerDataSetting("Unlocked Fast Track", VanillaSprites.FastTrackModeIcon,
                    "btd6_fasttrackpack", LootFrom.iap,
                    t => GetPlayer().Data.unlockedFastTrack = t),
                new PurchasePlayerDataSetting("Unlocked Rogue Legends", VanillaSprites.LegendsBtnFeatureRogue,
                    "btd6_legendsrogue", LootFrom.iap),
                new PurchasePlayerDataSetting("Unlocked Frontier Legends", VanillaSprites.LegendsBtnFeatureFrontier,
                    "btd6_legendsfrontier", LootFrom.iap),
                new PurchasePlayerDataSetting("Unlocked Map Editor", VanillaSprites.MapEditorBtn,
                    "btd6_mapeditorsupporter_new", LootFrom.iap,
                    t => GetPlayer().Data.hasUnlockedMapEditor = t),
                new KonFuzePlayerDataSetting("Monkey Money", VanillaSprites.MonkeyMoneyShop, 0,
                    () => GetPlayer().Data.monkeyMoney),
                new MonkeyKnowledgePlayerDataSetting("Monkey Knowledge", VanillaSprites.KnowledgeIcon, 0,
                    () => GetPlayer().Data.knowledgePoints),
                new RankPlayerDataSetting(GetPlayer).SetReloadAll(),
                new NumberPlayerDataSetting("XP", VanillaSprites.PlayerXPIcon, 0, RankPlayerDataSetting.GetXpProgress,
                    RankPlayerDataSetting.SetXpProgress).SetReloadAll(),

                new NumberPlayerDataSetting("Trophies", VanillaSprites.TrophyIcon, 0,
                    () => GetPlayer().Data.trophies.ValueInt,
                    t => GetPlayer().GainTrophies(t - GetPlayer().Data.trophies.ValueInt, "")),
                new BoolPlayerDataSetting("Unlocked Creator Hub", VanillaSprites.CreatorHubUnlock, false,
                    () => GetPlayer().Data.hasUnlockedCreatorHub, t => GetPlayer().Data.hasUnlockedCreatorHub = t),
                new NumberPlayerDataSetting("Rogue XP", VanillaSprites.RogueXpShopIconLarge, 0,
                    () => GetPlayer().Data.legendsData.rogueLegendXp,
                    t => GetPlayer().Data.legendsData.rogueLegendXp = t),
                new NumberPlayerDataSetting("Frontier Bananas", VanillaSprites.FrontierGoldenBananas, 0,
                    () => FrontierSaveData?.Currency ?? 0, t =>
                    {
                        if (FrontierSaveData is null) return;
                        FrontierSaveData.currency = t;
                    }),
                new NumberPlayerDataSetting("Frontier Lives", VanillaSprites.LivesIcon2, 0,
                    () => FrontierSaveData?.lives ?? 0, t =>
                    {
                        if (FrontierSaveData is null) return;
                        FrontierSaveData.lives = t;
                    }),
                new BoolPlayerDataSetting("Unlocked Big Bloons", VanillaSprites.BigBloonModeIcon, false,
                    () => GetPlayer().Data.unlockedBigBloons, t => GetPlayer().Data.unlockedBigBloons = t),
                new BoolPlayerDataSetting("Unlocked Small Bloons", VanillaSprites.SmallBloonModeIcon, false,
                    () => GetPlayer().Data.unlockedSmallBloons, t => GetPlayer().Data.unlockedSmallBloons = t),
                new BoolPlayerDataSetting("Unlocked Small Bosses", VanillaSprites.SmallBossModeIcon, false,
                    () => GetPlayer().Data.unlockedSmallBosses, t => GetPlayer().Data.unlockedSmallBosses = t),
                new BoolPlayerDataSetting("Unlocked Big Monkeys", VanillaSprites.BigMonkeysModeIcon, false,
                    () => GetPlayer().Data.unlockedBigTowers, t => GetPlayer().Data.unlockedBigTowers = t),
                new BoolPlayerDataSetting("Unlocked Small Monkeys", VanillaSprites.SmallMonkeysModeIcon, false,
                    () => GetPlayer().Data.unlockedSmallTowers, t => GetPlayer().Data.unlockedSmallTowers = t),

                new NumberPlayerDataSetting("Tower Gift Unlock Pops", VanillaSprites.GiftBoxIcon, 0,
                    () => GetPlayer().Data.towerUnlockProgresses
                        .TryGetValue(GetPlayer().Data.selectedTowerForUnlockProgression ?? "editplayerdata",
                            out var val)
                        ? val.ValueInt
                        : 0,
                    t =>
                    {
                        var dict = GetPlayer().Data.towerUnlockProgresses;
                        var key = GetPlayer().Data.selectedTowerForUnlockProgression ?? "editplayerdata";
                        if (dict.TryGetValue(key, out var val)) val.Value = t;
                        else dict[key] = new KonFuze_NoShuffle(t);
                    })
            }
        },
        {
            "Trophy Store", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values             
        },
        {
            "Skins", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Heroes", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Maps", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Maps - Coop", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Towers", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Powers", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Instas", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Banners", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Badges", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Perks", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values 
        },
        {
            "Achievements", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values
        },
        {
            "Stats", new List<PlayerDataSetting>() // filled from StatsBySource in InitStats
        },
        {
            "Artifacts", new List<PlayerDataSetting>() // uses a loop to reduce hard-coded values 
        }
    };

    private static FrontierGameSaveData? FrontierSaveData {
        get
        {
            var selected = Game.Player.Data.legendsData.selectedFrontierSave;
            return selected != null && Game.Player.Data.legendsData.frontierSaves.TryGetValue(selected, out var ret)
                ? ret
                : null;
        }
    }
    private static RogueGameSaveData? RogueSaveData {
        get
        {
            var selected = Game.Player.Data.legendsData.selectedRogueSave;
            return selected != null && Game.Player.Data.legendsData.rogueSaves.TryGetValue(selected, out var ret)
                ? ret
                : null;
        }
    }

    public static void SerializeAllSettings(FileStream file)
    {
        if (GetPlayer().OnlineData == null)
        {
            Settings["Badges"].RemoveAll(s => s.Name.StartsWith("CT")); // contested territory doesn't work w/o OnlineData
        }

        var writer = new Utf8JsonWriter(file);

        writer.WriteStartObject();
        foreach (var category in Settings.Keys)
        {
            writer.WriteStartObject(category);
            foreach (var setting in Settings[category])
            {
                writer.WritePropertyName(setting.GetId());
                setting.Serialize(writer);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();

        writer.Dispose();
    }
    
    private static ReadOnlySpan<byte> Utf8Bom => new byte[] {0xEF, 0xBB, 0xBF};
    public static void DeserializeAllSettings(string file)
    {
        if (GetPlayer().OnlineData == null)
        {
            Settings["Badges"].RemoveAll(s => s.Name.StartsWith("CT")); // contested territory doesn't work w/o OnlineData
        }

        ReadOnlySpan<byte> jsonReadOnlySpan = File.ReadAllBytes(file);
        if (jsonReadOnlySpan.StartsWith(Utf8Bom)) jsonReadOnlySpan = jsonReadOnlySpan[Utf8Bom.Length..];

        var reader = new Utf8JsonReader(jsonReadOnlySpan);

        reader.Read(); // start object
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            var category = reader.GetString()!;

            reader.Read(); // start object
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) break;

                var settingId = reader.GetString()!;

                reader.Read();
                if (Settings.TryGetValue(category, out var settings))
                {
                    settings.Find(s => s.GetId() == settingId)?.Deserialize(ref reader);
                }
            }
        }
    }

    private static bool _isOpen;

    private const int EntriesPerPage = 5;

    public static void InitSettings(ProfileModel data)
    {
        Settings["Trophy Store"].Clear();
        Settings["Skins"].Clear();
        Settings["Heroes"].Clear();
        Settings["Maps"].Clear();
        Settings["Maps - Coop"].Clear();
        Settings["Towers"].Clear();
        Settings["Powers"].Clear();
        Settings["Instas"].Clear();
        Settings["Banners"].Clear();
        Settings["Badges"].Clear();
        
        foreach (var item in GameData.Instance.trophyStoreItems.GetAllItems())
        {
            Settings["Trophy Store"].Add(new BoolPlayerDataSetting(item.GetLocalizedShortName()+" Enabled", item.icon.AssetGUID,
                false,
                () => Game.Player.EnabledTrophyStoreItems().Contains(item.Id),
                val => data.trophyStorePurchasedItems[item.Id].enabled = val
            ).Unlockable(
                () => !data.trophyStorePurchasedItems.ContainsKey(item.Id),
                () => Game.Player.AddTrophyStoreItem(item.id)));
        }
        
        foreach (var skin in GameData.Instance.skinsData.SkinList.items)
        {
            if (skin.isDefaultTowerSkin)
            {
                Settings["Heroes"].Add(new HeroPlayerDataSetting(skin));
                continue;
            }
            
            Settings["Skins"].Add(new BoolPlayerDataSetting(
                LocalizationManager.Instance.Format(skin.skinName),
                skin.icon.AssetGUID, false,
                () => GetPlayer().Data.unlockedTowerSkins.Contains(skin.name),
                val =>
                {
                    if (val) GetPlayer().Data.unlockedTowerSkins.Add(skin.name);
                    else GetPlayer().Data.unlockedTowerSkins.Remove(skin.name);
                }));
        }
        
        foreach (var achievement in GameData.Instance.achievements.achievements)
        {
            Settings["Achievements"].Add(new BoolPlayerDataSetting(
                LocalizationManager.Instance.Format(achievement.name),
                achievement.achievementIcon.AssetGUID, false,
                () =>
                {
                    var list = achievement.legendsName != ""
                        ? GetPlayer().Data.legendsData.featsClaimed
                        : GetPlayer().Data.achievementsClaimed;
                    return list.Contains(achievement.achievementId);
                },
                t =>
                {
                    var claimed = achievement.legendsName != ""
                        ? GetPlayer().Data.legendsData.featsClaimed
                        : GetPlayer().Data.achievementsClaimed;

                    Game.instance.achievementManager.TryGetActiveAchievement(achievement.achievementId, out var active);

                    if (t)
                    {
                        claimed.Add(achievement.achievementId);
                        if (achievement.legendsName != "") GetPlayer().Data.legendsData.featsProgress[achievement.achievementId] = achievement.achievementGoal;
                        else GetPlayer().Data.achievementsProgress[achievement.achievementId] = achievement.achievementGoal;
                        if (active == null) return;
                        active.claimed = true;
                        active.currentProgress = active.Goal;
                    }
                    else
                    {
                        claimed.Remove(achievement.achievementId);
                        if (achievement.legendsName != "") GetPlayer().Data.legendsData.featsProgress[achievement.achievementId] = 0;
                        else GetPlayer().Data.achievementsProgress[achievement.achievementId] = 0;
                        if (active == null) return;
                        active.claimed = false;
                        active.currentProgress = 0;
                    }
                }));
        }

        foreach (var legend in Enum.GetValues<LegendType>())
        {
            foreach (var achievement in GameData.Instance.GetLegendsFeatsData(legend).featDatas)
            {
                Settings["Achievements"].Add(new BoolPlayerDataSetting(
                    LocalizationManager.Instance.Format(achievement.name),
                    achievement.icon.AssetGUID, false,
                    () => GetPlayer().Data.legendsData.featsClaimed.Contains(achievement.featId),
                    t =>
                    {
                        var id = achievement.featId;
                        var activeFeat = GameData.Instance.rogueData.featsData.GetActiveFeat(id);

                        if (t)
                        {
                            GetPlayer().Data.legendsData.featsClaimed.Add(id);
                            GetPlayer().Data.legendsData.featsProgress[id] = achievement.goal;
                            if (activeFeat == null) return;
                            activeFeat.claimed = true;
                            activeFeat.currentProgress = activeFeat.Goal;
                        }
                        else
                        {
                            GetPlayer().Data.legendsData.featsClaimed.Remove(id);
                            GetPlayer().Data.legendsData.featsProgress.Remove(id);
                            if (activeFeat == null) return;
                            activeFeat.claimed = false;
                            activeFeat.currentProgress = 0;
                        }
                    }));
            }
        }
        
        foreach (var details in GameData.Instance.mapSet.StandardMaps.ToIl2CppList())
        {
            Settings["Maps"].Add(new MapPlayerDataSetting(details, data.mapInfo.GetMap(details.id), false)
                .Unlockable(
                    () => !data.mapInfo.IsMapUnlocked(details.id),
                    () => data.mapInfo.UnlockMap(details.id)));
            Settings["Maps - Coop"].Add(new MapPlayerDataSetting(details, data.mapInfo.GetMap(details.id), true)
                .Unlockable(
                    () => !data.mapInfo.IsMapUnlocked(details.id),
                    () => data.mapInfo.UnlockMap(details.id)));
        }
        
        foreach (var power in Game.instance.model.powers)
        {
            if (power.name is "DungeonStatue" or "SpookyCreature") continue;

            Settings["Powers"].Add(new PowerPlayerDataSetting(power, GetPlayer).Unlockable(
                () => power.IsPowerPro && (!data.powersProSaveData.dataByPower.TryGetValue(power.PowerId, out var model) || model.unlockedTier.ValueInt == 0),
                () =>
                {
                    if (!data.powersProSaveData.dataByPower.ContainsKey(power.PowerId))
                    {
                        data.powersProSaveData.dataByPower[power.PowerId] = new PowersProPowerSaveData();
                    }
                    data.powersProSaveData.dataByPower[power.PowerId].unlockedTier.Value = 1;
                }));
        }

        foreach (var tower in Game.instance.GetTowerDetailModels())
        {
            if (tower.towerId == "Sheriff" || tower.towerId.StartsWith("PowersInShop")) continue;
            
            Settings["Towers"].Add(new TowerPlayerDataSetting(tower, GetPlayer).Unlockable(
                () => !data.unlockedTowers.Contains(tower.towerId),
                () =>
                {
                    Game.instance.towerGoalUnlockManager.CompleteGoalForTower(tower.towerId);
                    data.UnlockTower(tower.towerId);

                    foreach (var quest in Game.instance.questTrackerManager.QuestData.TowerUnlockQuestsContainer.items
                                 .ToList()
                                 .Where(quest => quest.towerId == tower.towerId))
                    {
                        var questData = Game.Player.GetQuestSaveData(quest.unlockQuestId);

                        questData.hasSeenQuest = true;
                        questData.hasSeenQuestCompleteDialogue = true;
                        questData.hasCollectedRewards = true;

                        foreach (var part in questData.questPartSaveData)
                        {
                            part.hasSeenQuestPart = true;
                            part.hasSeenQuestCompleteDialogue = true;
                            part.hasCollectedRewards = true;
                            part.completed = true;

                            foreach (var task in part.tasksSaveData)
                            {
                                task.hasCollectedRewards = true;
                                task.completed = true;
                            }
                        }

                        foreach (var task in questData.tasksSaveData)
                        {
                            task.hasCollectedRewards = true;
                            task.completed = true;
                        }

                        Game.Player.SetQuestSaveData(questData);
                    }
                }));

            Settings["Instas"].Add(new InstaMonkeyPlayerDataSetting(tower, GetPlayer));
        }
        
        foreach (var banner in GameData.Instance.profileBanners.profileBanners)
        {
            var storeItem = GameData.Instance.trophyStoreItems.GetStoreItem(banner.trophyStoreId);
            var name = storeItem?.GetLocalizedShortName() ?? "Default Banner";
            Settings["Banners"].Add(new BoolPlayerDataSetting(name + (name.EndsWith(" Banner") ? "" : " Banner"),
                storeItem?.icon.AssetGUID ?? banner.iconSmall.AssetGUID, false,
                () => data.profileBanner == banner.id,
                t => data.profileBanner = t ? banner.id : GameData.Instance.profileBanners.defaultBanner.id).SetReloadAll());
        }
        foreach (var banner in GameData.Instance.teamsData.teamBanners.profileBanners)
        {
            var storeItem = GameData.Instance.teamsData.teamsStoreItems.GetStoreItem(banner.trophyStoreId);
            if (storeItem == null) continue; // no default banner for this one

            var name = storeItem.GetLocalizedShortName();
            Settings["Banners"].Add(new BoolPlayerDataSetting(name + (name.EndsWith(" Banner") ? "" : " Banner"),
                storeItem.icon.AssetGUID, false,
                () => data.profileBanner == banner.id,
                t => data.profileBanner = t ? banner.id : GameData.Instance.profileBanners.defaultBanner.id).SetReloadAll());
        }
        
        foreach (var list in GameData.Instance.artifactsData.artifactModelsByType.Values())
        {
            foreach (var artifact in list) {
                Settings["Artifacts"].Add(new ArtifactPlayerDataSetting(artifact));
            }
        }

        foreach (var (id, perk) in GameData.Instance.perkData.perkDatas.Entries())
        {
            Settings["Perks"].Add(new PerkPlayerDataSetting(id, perk.model));
        }

        Settings["Badges"].Add(new NumberPlayerDataSetting("Odyssey Stars", VanillaSprites.OdysseyStarIcon, 0,
                () => GetPlayer().Data.completedOdysseys.GetValues().ToList().Sum(v => v.ValueInt + 3),
                t => GetPlayer().Data.completedOdysseys["EditPlayerData"] = new KonFuze_NoShuffle(
                    t - GetPlayer().Data.completedOdysseys.Keys().ToList().Where(k=>k != "EditPlayerData")
                        .Sum(k=>GetPlayer().Data.completedOdysseys[k].ValueInt+3) - 3)));
        
        Settings["Badges"].Add(new SocialSeasonBadgePlayerDataSetting(GameData.Instance.socialSeasonBadges.badgeDatas.ToList().Max(b=>b.seasonNumber)));
        
        foreach (var boss in Enum.GetValues<BossType>())
        {
            Settings["Badges"].Add(new NumberPlayerDataSetting($"{boss} Normal",
                VanillaSprites.ByName[$"{boss}Badge"], 0,
                () => GetPlayer().Data.bossMedals.ContainsKey((int)boss)
                    ? GetPlayer().Data.bossMedals[(int)boss].normalBadges.ValueInt
                    : 0,
                t =>
                {
                    if (!GetPlayer().Data.bossMedals.ContainsKey((int)boss))
                    {
                        GetPlayer().Data.bossMedals[(int)boss] = new BossMedalSaveData();
                    }

                    GetPlayer().Data.bossMedals[(int)boss].normalBadges.Value = t;
                }));
            Settings["Badges"].Add(new NumberPlayerDataSetting($"{boss} Elite",
                    VanillaSprites.ByName[$"{boss}EliteBadge"], 0,
                () => GetPlayer().Data.bossMedals.ContainsKey((int)boss)
                    ? GetPlayer().Data.bossMedals[(int)boss].eliteBadges.ValueInt
                    : 0,
                t =>
                {
                    if (!GetPlayer().Data.bossMedals.ContainsKey((int)boss))
                    {
                        GetPlayer().Data.bossMedals[(int)boss] = new BossMedalSaveData();
                    }

                    GetPlayer().Data.bossMedals[(int)boss].eliteBadges.Value = t;
                }));
        }

        var badgeToName = new Dictionary<LeaderboardBadgeType, string> {
            {LeaderboardBadgeType.BlackDiamond, "1st"},
            {LeaderboardBadgeType.RedDiamond, "2nd"},
            {LeaderboardBadgeType.BlueDiamond, "3rd"},
            {LeaderboardBadgeType.GoldDiamond, "Top 50"},
            {LeaderboardBadgeType.DoubleGold, "Top 1%"},
            {LeaderboardBadgeType.GoldSilver, "Top 10%"},
            {LeaderboardBadgeType.DoubleSilver, "Top 25%"},
            {LeaderboardBadgeType.Silver, "Top 50%"},
            {LeaderboardBadgeType.Bronze, "Top 75%"},
        };
        foreach (var leaderboard in badgeToName.Keys)
        {
            var name = leaderboard == LeaderboardBadgeType.BlueDiamond ? "Diamond" : leaderboard.ToString();
            Settings["Badges"].Add(new NumberPlayerDataSetting($"Boss {badgeToName[leaderboard]}",
                    VanillaSprites.ByName[$"BossMedalEvent{name}Medal"], 0,
                () => GetPlayer().Data.bossLeaderboardMedals.ContainsKey((int)leaderboard) ? GetPlayer().Data.bossLeaderboardMedals[(int)leaderboard].ValueInt : 0,
                t =>
                {
                    if (!GetPlayer().Data.bossLeaderboardMedals.ContainsKey((int)leaderboard))
                    {
                        GetPlayer().Data.bossLeaderboardMedals[(int)leaderboard] = new KonFuze_NoShuffle();
                    }
                    
                    GetPlayer().Data.bossLeaderboardMedals[(int)leaderboard].Value = t;
                }));
        }
        foreach (var leaderboard in badgeToName.Keys)
        {
            var name = leaderboard == LeaderboardBadgeType.BlueDiamond ? "Diamond" : leaderboard.ToString();
            Settings["Badges"].Add(new NumberPlayerDataSetting($"Elite Boss {badgeToName[leaderboard]}",
                VanillaSprites.ByName[$"EliteBossMedalEvent{name}Medal"], 0,
                () => GetPlayer().Data.bossLeaderboardEliteMedals.ContainsKey((int)leaderboard) ? GetPlayer().Data.bossLeaderboardEliteMedals[(int)leaderboard].ValueInt : 0,
                t =>
                {
                    if (!GetPlayer().Data.bossLeaderboardEliteMedals.ContainsKey((int)leaderboard))
                    {
                        GetPlayer().Data.bossLeaderboardEliteMedals[(int)leaderboard] = new KonFuze_NoShuffle();
                    }
                    
                    GetPlayer().Data.bossLeaderboardEliteMedals[(int)leaderboard].Value = t;
                }));
        }
        foreach (var leaderboard in badgeToName.Keys)
        {
            var name = leaderboard == LeaderboardBadgeType.BlueDiamond ? "Diamond" : leaderboard.ToString();
            Settings["Badges"].Add(new NumberPlayerDataSetting($"Race {badgeToName[leaderboard]}",
                    VanillaSprites.ByName[$"MedalEvent{name}Medal"], 0,
                () => GetPlayer().Data.raceMedalData.ContainsKey((int)leaderboard) ? GetPlayer().Data.raceMedalData[(int)leaderboard].ValueInt : 0,
                t =>
                {
                    if (!GetPlayer().Data.raceMedalData.ContainsKey((int)leaderboard))
                    {
                        GetPlayer().Data.raceMedalData[(int)leaderboard] = new KonFuze_NoShuffle();
                    }
                    
                    GetPlayer().Data.raceMedalData[(int)leaderboard].Value = t;
                }));
        }
        
        badgeToName = new Dictionary<LeaderboardBadgeType, string> {
            {LeaderboardBadgeType.BlackDiamond, "1st"},
            {LeaderboardBadgeType.RedDiamond, "2nd"},
            {LeaderboardBadgeType.BlueDiamond, "3rd"},
            {LeaderboardBadgeType.GoldDiamond, "4th-10th"},
            {LeaderboardBadgeType.DoubleGold, "11th-20th"},
            {LeaderboardBadgeType.Silver, "21st-40th"},
            {LeaderboardBadgeType.Bronze, "41st-60th"},
        };
        foreach (var leaderboard in badgeToName.Keys)
        {
            var name = leaderboard == LeaderboardBadgeType.BlueDiamond ? "Diamond" : leaderboard.ToString();
            Settings["Badges"].Add(new NumberPlayerDataSetting($"CT Local {badgeToName[leaderboard]}",
                    VanillaSprites.ByName[$"CtLocalPlayer{name}Medal"], 0,
                () => GetPlayer().GetCtLeaderboardBadges(false).ContainsKey((int)leaderboard) ? GetPlayer().GetCtLeaderboardBadges(false)[(int)leaderboard].ValueInt : 0,
                t =>
                {
                    if (!GetPlayer().GetCtLeaderboardBadges(false).ContainsKey((int)leaderboard))
                    {
                        GetPlayer().GetCtLeaderboardBadges(false)[(int)leaderboard] = new KonFuze_NoShuffle();
                    }

                    GetPlayer().GetCtLeaderboardBadges(false)[(int)leaderboard].Value = t;
                }));
        }
        
        badgeToName = new Dictionary<LeaderboardBadgeType, string> {
            {LeaderboardBadgeType.BlueDiamond, "Top 25"},
            {LeaderboardBadgeType.GoldDiamond, "Top 100"},
            {LeaderboardBadgeType.DoubleGold, "Top 1%"},
            {LeaderboardBadgeType.GoldSilver, "Top 10%"},
            {LeaderboardBadgeType.DoubleSilver, "Top 25%"},
            {LeaderboardBadgeType.Silver, "Top 50%"},
            {LeaderboardBadgeType.Bronze, "Top 75%"},
        };
        foreach (var leaderboard in badgeToName.Keys)
        {
            var name = leaderboard == LeaderboardBadgeType.BlueDiamond ? "Diamond" : leaderboard.ToString();
            Settings["Badges"].Add(new NumberPlayerDataSetting($"CT Global {badgeToName[leaderboard]}",
                VanillaSprites.ByName[$"CtGlobalPlayer{name}Medal"], 0,
                () => GetPlayer().GetCtLeaderboardBadges(true).ContainsKey((int)leaderboard) ? GetPlayer().GetCtLeaderboardBadges(true)[(int)leaderboard].ValueInt : 0,
                t =>
                {
                    if (!GetPlayer().GetCtLeaderboardBadges(true).ContainsKey((int)leaderboard))
                    {
                        GetPlayer().GetCtLeaderboardBadges(true)[(int)leaderboard] = new KonFuze_NoShuffle();
                    }

                    GetPlayer().GetCtLeaderboardBadges(true)[(int)leaderboard].Value = t;
                }));
        }

        foreach (var cat in Settings.Keys) foreach (var s in Settings[cat]) s.Category = cat;
    }

    private const string MainGame = "Main Game";

    private static readonly Dictionary<string, List<PlayerDataSetting>> StatsBySource = new()
    {
        {
            MainGame, new List<PlayerDataSetting>
            {
                new NumberPlayerDataSetting("Games Won", VanillaSprites.TrophyIcon, 0,
                    () => GetPlayer().Data.completedGame, t => GetPlayer().Data.completedGame = t),
                new NumberPlayerDataSetting("Highest Round (All Time)", VanillaSprites.BadIcon, 0,
                    () => GetPlayer().Data.highestSeenRound, t => GetPlayer().Data.highestSeenRound = t),
                new NumberPlayerDataSetting("Highest Round (Current Version)", VanillaSprites.ZomgIcon, 0,
                    () => GetPlayer().Data.highestSeenRoundCurrentVersion, t => GetPlayer().Data.highestSeenRoundCurrentVersion = t),
                new NumberPlayerDataSetting("Daily Reward Chests Opened", VanillaSprites.DailyChestIcon, 0,
                    () => GetPlayer().Data.dailyRewardIndex, t => GetPlayer().Data.dailyRewardIndex = t),
                new NumberPlayerDataSetting("Challenges Completed", VanillaSprites.ChallengesIcon, 0,
                    () => GetPlayer().Data.totalDailyChallengesCompleted, t => GetPlayer().Data.totalDailyChallengesCompleted = t),
                new KonFuzePlayerDataSetting("Odysseys Completed", VanillaSprites.OdysseyStarIcon, 0,
                    () => GetPlayer().Data.totalCompletedOdysseys),
                new KonFuzePlayerDataSetting("Lifetime Trophies", VanillaSprites.TrophyIcon, 0,
                    () => GetPlayer().Data.lifetimeTrophies),
                new NumberPlayerDataSetting("Collection Chests Opened", VanillaSprites.CollectionEventLootIconChristmas, 0,
                    () => GetPlayer().Data.collectionEventCratesOpened, t => GetPlayer().Data.collectionEventCratesOpened = t),
                new NumberPlayerDataSetting("Golden Bloons Popped", VanillaSprites.GoldenBloonIcon, 0,
                    () => GetPlayer().Data.goldenBloonsPopped, t => GetPlayer().Data.goldenBloonsPopped = t),
                new NumberPlayerDataSetting("Monkey Team Wins", VanillaSprites.MonkeyTeamsIcon, 0,
                    () => GetPlayer().Data.monkeyTeamsWins, t => GetPlayer().Data.monkeyTeamsWins = t),
                new NumberPlayerDataSetting("Continues", VanillaSprites.ContinueIcon, 0,
                    () => GetPlayer().Data.continuesUsed.ValueInt, t => GetPlayer().Data.continuesUsed.Value = t),
                new NumberPlayerDataSetting("Challenges Played", VanillaSprites.ChallengesIcon, 0,
                    () => GetPlayer().Data.challengesPlayed.ValueInt, t => GetPlayer().Data.challengesPlayed.Value = t),
                new NumberPlayerDataSetting("Hosted Coop Games", VanillaSprites.CoOpIcon, 0,
                    () => GetPlayer().Data.hostedCoopGames, t => GetPlayer().Data.hostedCoopGames = t),
            }
        }
    };

    private static readonly List<(string, string)> DedupeStats = new() { ("coopCashSent", "coopCashGiven") };
    private static readonly HashSet<string> IgnoredStatProperties = new() { "gameID" };

    private static Dictionary<string, string> StatIcons => new()
    {
        { "gamesPlayed", VanillaSprites.HomePlayBtn },
        { "totalTowersPlaced", VanillaSprites.DartMonkey000 },
        { "totalTowersSold", VanillaSprites.CurseNoSelling },
        { "totalUpgradesPurchased", VanillaSprites.UpgradeBtn },
        { "timesHeroPlaced", VanillaSprites.Quincy },
        { "timesHeroSold", VanillaSprites.CurseNoSelling },
        { "timesGameRestarted", VanillaSprites.RestartBtn },
        { "thirdLevelHeroAbilityUsed", VanillaSprites.RapidShotIcon },
        { "tenthLevelHeroAbilityUsed", VanillaSprites.StormOfArrowsIcon },
        { "coopMaxHeroesPlacedOnScreen", VanillaSprites.AllHeroesIcon },
        { "coopPowersUsed", VanillaSprites.PowersProPack2Shop },
        { "coopInstaMonkeysUsed", VanillaSprites.InstaMonkeysBtn },
        { "coopMapsBeaten", VanillaSprites.CentreMapIcon },
        { "coop2PlayerMapsBeaten", VanillaSprites.CentreMapIcon },
        { "coop3PlayerMapsBeaten", VanillaSprites.CentreMapIcon },
        { "coop4PlayerMapsBeaten", VanillaSprites.CentreMapIcon },
        { "reportedFirstPurchase", VanillaSprites.ShopBtn },
        { "bloonPopsOnPeninsula", VanillaSprites.MapSelectPeninsulaButton },
        { "bloonPopsMasterAlchemist", VanillaSprites.Alchemist050 },
        { "bloonsRevealedByShimmer", VanillaSprites.ShimmerUpgradeIcon },
        { "masterOfLife", VanillaSprites.LivesIcon },
        { "rainbowBloonsPoppedWithMagic", VanillaSprites.RainbowBloonsIcon },
        { "adoraDarkTempleTransformed", VanillaSprites.VoidoraPortraitLvl20SunGodVengful },
        { "axisOfHavok", VanillaSprites.T5SnipersIcon },
        { "kaliMaa", VanillaSprites.BloodSacrificeAA },
        { "toolsToDarwinUpgradeCount", VanillaSprites.UpgradeBtn },
        { "instaCenturyTowerCount", VanillaSprites.InstaMonkeysBtn },
        { "tier5InstasUsed", VanillaSprites.InstaRandomTier5 },
        { "dartlingGunnerPops", VanillaSprites.DartlingGunnerIcon },
        { "crashOfTheTitansCount", VanillaSprites.FortifiedBloonsIcon },
        { "moabTakedownsCount", VanillaSprites.MOABIcon },
        { "redeployChinookCount", VanillaSprites.SupportChinookIcon },
        { "perfectParagon", VanillaSprites.ParagonIcon },
        { "criticalHits", VanillaSprites.Hit },
        { "studentLoans", VanillaSprites.StudentLoans },
        { "gluedBloons", VanillaSprites.GlueGunnerIcon },
        { "illBeBackMoneySpent", VanillaSprites.ContinueBtn },
        { "hasPlacedVtsg", VanillaSprites.AdoraPortraitLvl20SunGodVengeful },
        { "caveMonkeyRestingPlaceHits", VanillaSprites.CaveMonkeyIcon },
        { "coopCashRecieved", VanillaSprites.CashDropIcon },
        { "ecoEarned", VanillaSprites.StartingCash },
        { "bloonsPopped", VanillaSprites.Red },
        { "coopBloonsPopped", VanillaSprites.Coop2PlayerIcon },
        { "camosPopped", VanillaSprites.CamoBloonIcon },
        { "leadPopped", VanillaSprites.LeadBloonIcon },
        { "fortifiedPopped", VanillaSprites.FortifiedBloonsIcon },
        { "purplesPopped", VanillaSprites.PurpleBloonIcon },
        { "regrowPopped", VanillaSprites.RegrowBloonIcon },
        { "ceramicsPopped", VanillaSprites.CeramicBloonIcon },
        { "moabsPopped", VanillaSprites.MoabBloonIcon },
        { "bfbsPopped", VanillaSprites.BfbIcon },
        { "zomgsPopped", VanillaSprites.ZomgIcon },
        { "goldsPopped", VanillaSprites.GoldenBloonIcon },
        { "ddtsPopped", VanillaSprites.DdtIcon },
        { "badsPopped", VanillaSprites.BadIcon },
        { "bloonsLeaked", VanillaSprites.LivesIcon },
        { "cashEarned", VanillaSprites.StartingCash },
        { "coopCashGiven", VanillaSprites.GiftBoxIcon },
        { "totalAbilitiesActivated", VanillaSprites.ActivatedAbilityIcon },
        { "totalPowersActivated", VanillaSprites.PowersIcon },
        { "instaMonkeysUsed", VanillaSprites.InstasIcon },
        { "dailyReidCount", VanillaSprites.DailyChestIcon },
        { "necroBloonsReanimated", VanillaSprites.NecroBloonIcon },
        { "bossesPopped", VanillaSprites.BossT5Icon },
        { "damageDoneToBosses", VanillaSprites.BossT1Icon },
        { "monkeyMoneyEarned", VanillaSprites.MonkeyMoneyShop },
        
        { "bossesDefeated", VanillaSprites.BossT1Icon },
        { "fullParty", VanillaSprites.FullParty },
        { "campaignMapsWon", VanillaSprites.MapBeginnerBtn },
        { "masterBlacksmith", VanillaSprites.MasterBlacksmith },
        { "overgeared", VanillaSprites.Overgeared },
        { "perfectAdventure", VanillaSprites.PerfectAdventure },
        { "perfectTrade", VanillaSprites.PerfectTrade },
        { "extractedArtifacts", VanillaSprites.ArtifactAddedPreservatives },
        { "totalBoostMonkeys", VanillaSprites.MonkeyBoost },
        { "tomfoolery", VanillaSprites.WhatTomfoolery },
        { "commonArtifactsCollected", GameData.Instance.rogueData.GetArtifactFrameOfType("common", 1).AssetGUID },
        { "rareArtifactsCollected", GameData.Instance.rogueData.GetArtifactFrameOfType("rare", 1).AssetGUID },
        { "legendaryArtifactsCollected", GameData.Instance.rogueData.GetArtifactFrameOfType("legendary", 1).AssetGUID },
        { "commonBoostsCollected", VanillaSprites.MonkeyBoost },
        { "rareBoostsCollected", VanillaSprites.MonkeyBoost },
        { "legendaryBoostsCollected", VanillaSprites.MonkeyBoost },
        { "spendStaminaAcrossAll", VanillaSprites.EncounterStamina },
        { "spendGoldInGeneralStore", VanillaSprites.Gold },
        { "extremeRunsCleared", VanillaSprites.FrontierPlayButtonExtreme },
        { "totalFishCaught", VanillaSprites.DartFish },
    };

    private sealed class StatComparer : IEqualityComparer<PropertyInfo>
    {
        public bool Equals(PropertyInfo? x, PropertyInfo? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            return SameStat(x, y);
        }

        public int GetHashCode(PropertyInfo obj) => 0;
    }
    
    private static IEnumerable<PropertyInfo> KonFuzeProperties(string source, Type type) => type.GetProperties()
        .Where(p => p.PropertyType == typeof(KonFuze) && p.CanWrite && !IgnoredStatProperties.Contains(p.Name)
            && (source != MainGame || p.Name is not "goldsPopped" and not "goldPopped")).Distinct(new StatComparer());

    private static IEnumerable<PropertyInfo> IntProperties(Type type) => type.GetProperties()
        .Where(p => p.PropertyType == typeof(int) && p.CanWrite && !IgnoredStatProperties.Contains(p.Name));
    
    private static string Humanize(string propName)
    {
        var spaced = Regex.Replace(propName, @"([a-z])([A-Z0-9])|([A-Z])([A-Z0-9][a-z0-9])", "$1$3 $2$4");
        return char.ToUpper(spaced[0]) + spaced[1..];
    }

    private static bool SameStat(PropertyInfo a, PropertyInfo b)
    {
        return a.Name == b.Name || DedupeStats.Contains((a.Name, b.Name)) || DedupeStats.Contains((b.Name, a.Name));
    }
    
    private static void AddReflectedStats(List<PlayerDataSetting> list, string source,
        Func<object?> basicOwner, Func<object?> globalOwner, Type globalType, string defaultIcon)
    {
        string Icon(string prop) => StatIcons.GetValueOrDefault(prop, defaultIcon);

        var basicProps = KonFuzeProperties(source, typeof(BasicStats)).ToList();
        foreach (var prop in basicProps)
        {
            var targets = new List<(Func<object?>, PropertyInfo)> { (basicOwner, prop) };

            var globalProp = KonFuzeProperties(source, globalType).FirstOrDefault(p => SameStat(p, prop));
            if (globalProp != null) targets.Add((globalOwner, globalProp));

            list.Add(new ReflectedKonFuzePlayerDataSetting($"{source}.{prop.Name}", Humanize(prop.Name),
                Icon(prop.Name), targets.ToArray()));
        }
        
        list.AddRange(KonFuzeProperties(source, globalType).Where(p => basicProps.All(b => !SameStat(b, p))).Select(prop =>
                new ReflectedKonFuzePlayerDataSetting($"{source}.{prop.Name}", Humanize(prop.Name), Icon(prop.Name), (globalOwner, prop))));
    }

    private static void AddLegendsSaveStats(List<PlayerDataSetting> list, string source, Func<object?> owner, Type type,
        string defaultIcon)
    {
        string Icon(string prop) => StatIcons.GetValueOrDefault(prop, defaultIcon);

        list.AddRange(IntProperties(type)
            .Select(prop => new NumberPlayerDataSetting(Humanize(prop.Name), Icon(prop.Name), 0, () =>
            {
                if (owner() is not { } o) return 0;

                if (prop.GetValue(o) is int i) return i;
                return 0;
            }, t =>
            {
                if (owner() is not { } o) return;
                prop.SetValue(o, t);
            })));
    }

    // run when menu opened!
    private static void InitStats()
    {
        StatsBySource[MainGame].RemoveAll(s => s is ReflectedKonFuzePlayerDataSetting);
        foreach (var legend in Enum.GetValues<LegendType>()) StatsBySource.Remove($"{legend} Legends");

        AddReflectedStats(StatsBySource[MainGame], MainGame,
            () => GetPlayer().Data.analyticsKonFuze.basicStats,
            () => GetPlayer().Data.analyticsKonFuze,
            typeof(AnalyticsKonFuze), VanillaSprites.HomePlayBtn);

        foreach (var legend in Enum.GetValues<LegendType>())
        {
            var source = $"{legend} Legends";
            var legendName = legend.ToString(); // same as nameof(LegendType.X)
            var icon = VanillaSprites.ByName[$"LegendsBtnFeature{legendName}"];

            var list = new List<PlayerDataSetting>();
            AddReflectedStats(list, source,
                () => GetPlayer().Data.analyticsKonFuze.GetLegendsStatsByName(legendName)?.basicStats,
                () => GetPlayer().Data.analyticsKonFuze.GetLegendsStatsByName(legendName),
                typeof(LegendsStats), icon);
            
            switch (legend)
            {
                case LegendType.Rogue:
                    if (RogueSaveData != null) AddLegendsSaveStats(list, source, ()=>RogueSaveData.totalCampaignStats, typeof(RogueCampaignStats), icon);
                    break;
                case LegendType.Frontier:
                    if (FrontierSaveData != null) AddLegendsSaveStats(list, source, ()=>FrontierSaveData.statsData, typeof(FrontierSaveStatsData), icon);
                    break;
            }

            StatsBySource[source] = list;
        }
        
        foreach (var cat in StatsBySource.Keys) foreach (var s in StatsBySource[cat]) s.Category = $"{cat} Stats";
    }
    
    private int NumPages => (ActiveSettings.Count(s => s.Name.ContainsIgnoreCase(_searchValue))-1) / EntriesPerPage + 1;

    private List<PlayerDataSetting> ActiveSettings => _category == "All"
        ? Settings.Aggregate(new List<PlayerDataSetting>(), (l, kv) => l.Concat(kv.Value).ToList())
        : _category == "Stats" && StatsBySource.TryGetValue(_statsSource, out var stats) ? stats
        : Settings[_category];

    private string _statsSource = MainGame;
    
    private readonly PlayerDataSettingDisplay[] _entries = new PlayerDataSettingDisplay[EntriesPerPage];

    private static TMP_InputField? _searchInput;
    private string _searchValue = "";
    private string _category = "General";
    private int _pageIdx;

    private ModHelperPanel _topArea;

    private static Btd6Player GetPlayer()
    {
        return Game.Player;
    }

    private const long MinTime = 60 * 30; // min 30 mins between tips popups
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static long _nextPurchasePopup;

    private static void OpenURL(string url) => Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    public enum TipsContext { Button, Purchase, Title }
    public static void TipsPopup(TipsContext ctx)
    {
        if (ctx != TipsContext.Button)
        {
            if (Now < _nextPurchasePopup) return;
            _nextPurchasePopup = Now + MinTime;
        }
        
        PopupScreen.instance.SafelyQueue(screen =>
        {
            screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Tips",
                ctx switch {
                    TipsContext.Purchase => "You just saved money!\n\nIf that means you can spare even $5, you can help fund the hundreds of hours I (a college kid) have put in to keep this passion project going.\n\nEither way, happy popping :)",
                    TipsContext.Button => "Heya! I'm a college kid working hard to keep this going in my spare time... for free! If that means even $5 to you, you can help keep it going.",
                    TipsContext.Title => "Heya! Looks like a new version of EditPlayerData just dropped. I work on this mod as a college kid in my spare time... for free! If that means even $5 to you, you can help keep it going.",
                    _ => throw new ArgumentOutOfRangeException(nameof(ctx), ctx, null)
                },
                new Action(() => { OpenURL("https://ko-fi.com/Q8Y72C1GST"); }), "I will!",
                null, "Nah :(",
                Popup.TransitionAnim.Scale, PopupScreen.BackGround.GreyNonDismissable);
        });
    }

    public override bool OnMenuOpened(Object data)
    {
        GetPlayer().Data.perksToggledOn = true;
        GetPlayer().Data.profilePerkData ??= new ProfilePerkData();
        InitStats();
        
        _isOpen = true;
        _statsSource = MainGame;

        if (GetPlayer().OnlineData == null)
        {
            Settings["Badges"].RemoveAll(s => s.Name.StartsWith("CT")); // contested territory doesn't work w/o OnlineData
        }
        
        GameMenu.contentBrowserTab.GetComponentFromChildrenByName<NK_TextMeshProUGUI>("Title").SetText("Player Data");
        GameMenu.libraryTab.gameObject.SetActive(false);

        RemoveChild("SearchBar");
        RemoveChild("FlavorDropdown");
        RemoveChild("RefreshBtn");
        RemoveChild("ButtonsGroup");
        RemoveChild("AccoladeNexusBtnGroup");

        GameMenu.requiresInternetObj.SetActive(false);

        GameMenu.previousPageBtn.SetOnClick(() => SetPage((_pageIdx - 1 + NumPages) % NumPages));
        GameMenu.nextPageBtn.SetOnClick(() => SetPage((_pageIdx + 1) % NumPages));
        GameMenu.previousPageBtn.interactable = GameMenu.nextPageBtn.interactable = true;
        
        // HierarchyPrinter.PrintTree(GameMenu.scrollRect.transform.parent.gameObject);
        
        if (GameMenu.scrollRect.content == null) GameMenu.scrollRect.content = GameMenu.gridLayoutGroup;
        
        var content = GameMenu.scrollRect.content.gameObject;
        var gridLayoutGroup = content.GetComponent<GridLayoutGroup>();
        if (gridLayoutGroup != null) UnityEngine.Object.DestroyImmediate(gridLayoutGroup);
        var verticalLayoutGroup = content.GetComponent<VerticalLayoutGroup>() ?? content.AddComponent<VerticalLayoutGroup>();
        verticalLayoutGroup.SetPadding(50);
        verticalLayoutGroup.spacing = 50;
        verticalLayoutGroup.childControlWidth = true;
        verticalLayoutGroup.childControlHeight = true;
        GameMenu.scrollRect.rectTransform.sizeDelta += new Vector2(0, 25);
        GameMenu.scrollRect.rectTransform.localPosition += new Vector3(0, 100, 0);

        var bar = GameMenu.gameObject.FindObject("FiltersBar");
        bar.DestroyAllChildren();
        _topArea = bar.AddModHelperPanel(new Info("TopArea")
            {
                Y = -325, Height = 220, Pivot = new Vector2(0.5f, 1),
                AnchorMin = new Vector2(0, 1), AnchorMax = new Vector2(1, 1)
            }, layoutAxis: RectTransform.Axis.Horizontal, padding: 50);

        GenerateEntries();
        var options = new List<string> { "All" }.Concat(Settings.Keys).ToList();
        _topArea.AddDropdown(new Info("Category", 775, 150),
            options.ToIl2CppList(), 1850, new Action<int>(i =>
            {
                _category = options.ElementAt(i);
                SetPage(0);
            }), VanillaSprites.BlueInsertPanelRound, 80f).Dropdown.value = 1;
        _topArea.AddPanel(new Info("Spacing", InfoPreset.Flex));
        _searchInput = _topArea.AddInputField(new Info("Search", 1500, 150), _searchValue,
            VanillaSprites.BlueInsertPanelRound,
            new Action<string>(s =>
            {
                _searchValue = s;
                UpdateVisibleEntries();
            }),
            80f, TMP_InputField.CharacterValidation.None,
            TextAlignmentOptions.CaplineLeft, "Search...",
            50).InputField;
        
        _topArea.AddPanel(new Info("Spacing", InfoPreset.Flex));
        
        _topArea.AddButton(new Info("UnlockAll", 550, 200), VanillaSprites.GreenBtnLong, new Action(() =>
        {
            ActiveSettings.ForEach(s=>s.Unlock());
            
            Analytics.TrackFeature(_category, "unlock_all");
            UpdateVisibleEntries();
        })).AddText(new Info("UnlockAllText", 550, 200), "Unlock All", 60);
        _topArea.AddButton(new Info("SetAll", 550, 200), VanillaSprites.GreenBtnLong, new Action(() =>
        {
            PopupScreen.instance.SafelyQueue(screen =>
            {
                switch (_category)
                {
                    case "Powers":
                    {
                        NumberPlayerDataSetting.ShowPopup(screen, 0, n =>
                        {
                            foreach (var setting in ActiveSettings.Select(s => s as NumberPlayerDataSetting))
                            {
                                setting!.Setter(n);
                            }
                            
                            Analytics.TrackFeature(_category, "set_all");
                            UpdateVisibleEntries();
                        });
                        break;
                    }
                    case "Instas":
                    {
                        NumberPlayerDataSetting.ShowPopup(screen, 0, n =>
                        {
                            foreach (var setting in ActiveSettings.Select(s => s as InstaMonkeyPlayerDataSetting))
                            {
                                setting!.SetAll(n);
                            }
                            
                            Analytics.TrackFeature(_category, "set_all");
                            UpdateVisibleEntries();
                        });
                        break;
                    }
                    case "Artifacts" or "Achievements" or "Skins" or "Heroes" or "Perks":
                    {
                        BoolPlayerDataSetting.ShowPopup(screen, false, n =>
                        {
                            foreach (var setting in ActiveSettings.Select(s => s as BoolPlayerDataSetting))
                            {
                                setting!.Setter(n);
                            }
                            
                            Analytics.TrackFeature(_category, "set_all");
                            UpdateVisibleEntries();
                        });
                        break;
                    }
                }
            });
        })).AddText(new Info("SetAllText", 550, 200), "Set All", 60);

        var statSources = StatsBySource.Keys.ToList();
        _topArea.AddDropdown(new Info("StatsSource", 550, 200),
            statSources.ToIl2CppList(), 550, new Action<int>(i =>
            {
                _statsSource = statSources[i];
                SetPage(0);
            }), VanillaSprites.BlueInsertPanelRound, 52f);
        _topArea.AddPanel(new Info("Special Button Filler", 550, 200));
        _topArea.AddButton(new Info("Tips", 550, 200), VanillaSprites.PurpleBtnLong, new Action(() => TipsPopup(TipsContext.Button)))
            .AddText(new Info("TipsText", 550, 200), "Tips!", 60);
        _topArea.AddButton(new Info("Settings", 200, 200), VanillaSprites.GreenBtnSquare, new Action(() =>
            {
                PopupScreen.instance.SafelyQueue(screen =>
                {
                    if (Analytics.Enabled)
                    {
                        screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Analytics",
                            "I collect minimal pseudononymous feature-usage analytics that aren't identifiable and can't be traced back to you. It helps me improve the mod for everyone, so I'd appreciate if they stayed on!",
                            new Action(() =>
                            {
                                Analytics.Enabled = false;
                            }), "Sorry, no", null, "Okay!", Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey);
                    }
                    else
                    {
                        screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Analytics",
                            "I collect minimal pseudononymous feature-usage analytics that aren't identifiable and can't be traced back to you. It helps me improve the mod for everyone, so please enable them!",
                            new Action(() =>
                            {
                                Analytics.Enabled = true;
                            }), "Enable!", null, "Sorry, no", Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey);
                    }
                });
            })).AddImage(new Info("Icon", 100, 100), VanillaSprites.SettingsIcon);

        // for no discernible reason, this defaults to 300
        GameMenu.scrollRect.scrollSensitivity = 50;
        _searchInput.text = _searchValue = "";

        UpdateVisibleEntries();
        
        return false;
    }

    public override void OnMenuClosed()
    {
        _isOpen = false;
        
        EditPlayerData.SaveProfile();
        _category = "General";
    }

    private void GenerateEntries()
    {
        GameMenu.scrollRect.content.GetComponentInChildren<HorizontalOrVerticalLayoutGroup>().spacing = 125;
        
        for (var i = 0; i < EntriesPerPage; i++)
        {
            _entries[i] = PlayerDataSettingDisplay.Generate($"Setting {i}");
            _entries[i].SetActive(false);
            _entries[i].AddTo(GameMenu.scrollRect.content);
        }
    }

    private void UpdateVisibleEntries()
    {
        EditPlayerData.SaveProfile();
        
        var anyUnlockable = ActiveSettings.Any(s => !s.IsUnlocked());
        _topArea.GetDescendent<ModHelperButton>("UnlockAll")?.SetActive(anyUnlockable);

        var canAddAll = _category is "Powers" or "Instas" or "Artifacts" or "Skins" or "Heroes" or "Achievements" or "Perks";
        _topArea.GetDescendent<ModHelperButton>("SetAll")?.SetActive(!anyUnlockable && canAddAll);
        
        var isStats = _category is "Stats";
        _topArea.GetDescendent<ModHelperDropdown>("StatsSource")?.SetActive(isStats);

        _topArea.GetDescendent<ModHelperPanel>("Special Button Filler")?.SetActive(!anyUnlockable && !canAddAll && !isStats);

        var settings = ActiveSettings.FindAll(s => s.Name.ContainsIgnoreCase(_searchValue));
        SetPage(_pageIdx, false);
        
        for (var i = 0; i < EntriesPerPage; i++)
        {
            var idx = _pageIdx * EntriesPerPage + i;
            var entry = _entries[i];

            if (idx >= settings.Count)
            {
                entry.SetActive(false);
            }
            else
            {
                if (settings[idx].GetType() == typeof(MapPlayerDataSetting)) ((MapPlayerDataSetting) settings[idx]).ReloadAllVisuals = UpdateVisibleEntries;
                entry.SetSetting(settings[idx]);
                if (settings[idx].NeedsReloadAll) settings[idx].ReloadVisuals = UpdateVisibleEntries;
                entry.SetActive(true);
            }
        }
    }

    private void SetPage(int page, bool updateEntries=true)
    {
        if (_pageIdx != page) GameMenu.scrollRect.verticalNormalizedPosition = 1f;
        _pageIdx = Mathf.Clamp(page, 0, NumPages-1);

        GameMenu.totalPages = NumPages;
        GameMenu.SetCurrentPage(_pageIdx + 1);

        // GameMenu.previousPageBtn.interactable = _pageIdx > 0;
        // GameMenu.nextPageBtn.interactable = _pageIdx < LastPage;

        if (updateEntries)
        {
            MenuManager.instance.buttonClick2Sound.Play("ClickSounds");
            UpdateVisibleEntries();            
        }
    }

    private void RemoveChild(string name)
    {
        var child = GameMenu.GetComponentFromChildrenByName<RectTransform>(name);
        if (child == null)
        {
            var err = $"The content browser has no child with the name {name}";
            ModHelper.Error<EditPlayerData>(err);
            Analytics.TrackError(new Exception(err));
            return;
        }

        child.gameObject.active = false;

    }
    
    [HarmonyPatch(typeof(TMP_InputField), nameof(TMP_InputField.KeyPressed))]
    // ReSharper disable once InconsistentNaming
    internal class TMP_InputField_KeyPressed
    {
        [HarmonyPrefix]
        internal static void Prefix(TMP_InputField __instance, ref Event evt)
        {
            if (_isOpen && __instance != _searchInput && (evt.character == '-' || !int.TryParse(__instance.text + evt.character, out _)))
            {
                evt.character = (char) 0;                
            }
        }
    }
}