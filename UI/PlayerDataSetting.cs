using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BTD_Mod_Helper.Api;
using BTD_Mod_Helper.Api.Components;
using BTD_Mod_Helper.Api.Enums;
using BTD_Mod_Helper.Extensions;
using EditPlayerData.Utils;
using HarmonyLib;
using Il2Cpp;
using Il2CppAssets.Scripts.Data;
using Il2CppAssets.Scripts.Data.MapSets;
using Il2CppAssets.Scripts.Data.Skins;
using Il2CppAssets.Scripts.Data.SocialSeasons;
using Il2CppAssets.Scripts.Models.Artifacts;
using Il2CppAssets.Scripts.Models.Powers;
using Il2CppAssets.Scripts.Models.Profile;
using Il2CppAssets.Scripts.Models.Store;
using Il2CppAssets.Scripts.Models.Store.Loot;
using Il2CppAssets.Scripts.Models.TowerSets;
using Il2CppAssets.Scripts.Unity;
using Il2CppAssets.Scripts.Unity.Player;
using Il2CppAssets.Scripts.Unity.UI_New.Popups;
using Il2CppAssets.Scripts.Utils;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppNinjaKiwi.Localization;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Action = System.Action;
using InstaTowerModel = Il2CppAssets.Scripts.Models.Profile.InstaTowerModel;
using Math = System.Math;
using PropertyInfo = System.Reflection.PropertyInfo;

namespace EditPlayerData.UI;

public abstract class PlayerDataSetting
{
    public readonly string Name;
    protected readonly string Icon;

    public string Category
    {
        private get;
        set;
    }

    public Action? ReloadVisuals
    {
        protected get;
        set;
    }
    public bool NeedsReloadAll { get; private set; }
    public PlayerDataSetting SetReloadAll()
    {
        NeedsReloadAll = true;
        return this;
    }
    
    private bool _unlockable;
    private Func<bool>? _isLocked;
    private Action? _unlock;
    private readonly string _name;
    private readonly string _icon;

    protected PlayerDataSetting(string name, string icon)
    {
        _name = name;
        _icon = icon;
        Name = name;
        Category = "unset";
        Icon = icon;
    }

    protected void TrackAnalytics(string? button = null) => Analytics.TrackFeature(Category, Name+(button != null ? $"-{button}" : ""));

    public ModHelperButton GetEditButton()
    {
        if (!_unlockable || !_isLocked!())
        {
            return ModHelperButton.Create(new Info("Edit", InfoPreset.FillParent), VanillaSprites.EditBtn,
                new Action(() =>
                {
                    PopupScreen.instance.SafelyQueue(ShowEditValuePopup);
                }));
        }
        
        var button = ModHelperButton.Create(new Info("Edit", InfoPreset.FillParent), VanillaSprites.GreenBtn,
            new Action(() =>
            {
                Unlock();
                TrackAnalytics("unlock");
                ReloadVisuals?.Invoke();
            }));
        button.AddImage(new Info("UnlockIcon", 120), VanillaSprites.LockIconOpen);

        return button;
    }

    /**
     * Returns whether it is unlocked, or true if it is not unlockable
     */
    public bool IsUnlocked()
    {
        return !_unlockable || !_isLocked!();
    }

    public PlayerDataSetting Unlockable(Func<bool> isLocked, Action unlock)
    {
        _unlockable = true;
        _isLocked = isLocked;
        _unlock = unlock;

        return this;
    }

    public void Unlock()
    {
        if (!IsUnlocked()) _unlock!();
    }

    public ModHelperComponent GetValueDisplay()
    {
        if (IsUnlocked()) return GetValue();
        
        var panel = ModHelperPanel.Create(new Info("Lock", InfoPreset.FillParent),
            layoutAxis: RectTransform.Axis.Horizontal);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleCenter;
            
        panel.AddImage(new Info("LockedIcon", 120), VanillaSprites.LockIcon);

        return panel;

    }

    public virtual ModHelperImage GetIcon()
    {
        return ModHelperImage.Create(new Info("Icon")
        {
            X = -50, Size = 350
        }, Icon);
    }

    protected abstract ModHelperComponent GetValue();
    protected abstract void ShowEditValuePopup(PopupScreen screen);
    public abstract void ResetToDefault();

    public virtual string GetId()
    {
        return _name.ToLower().Replace(' ', '_') + "[" + _icon + "]";
    }

    public void Serialize(Utf8JsonWriter writer)
    {
        if (!IsUnlocked())
        {
            writer.WriteStringValue("LOCKED");
        }
        else
        {
            SerializeSelf(writer);
        }
    }

    public void Deserialize(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.String && reader.GetString() == "LOCKED") return;
        Unlock(); // checks unlockable in func
        
        DeserializeSelf(ref reader);
    }
    
    protected abstract void SerializeSelf(Utf8JsonWriter writer);
    protected abstract void DeserializeSelf(ref Utf8JsonReader reader);
}

public abstract class TypedPlayerDataSetting<T> : PlayerDataSetting
{
    public readonly Func<T> Getter;
    public readonly Action<T> Setter;
    private readonly T _def;

    protected TypedPlayerDataSetting(string name, string icon, T def, Func<T> getter, Action<T> setter) : base(name, icon)
    {
        _def = def;
        Getter = getter;
        Setter = setter;
    }

    protected override ModHelperComponent GetValue()
    {
        var text = ModHelperText.Create(new Info("ValueText", InfoPreset.FillParent),
            Getter()+"", 70);
        text.Text.alignment = TextAlignmentOptions.Right;

        return text;
    }

    public override void ResetToDefault()
    {
        Setter(_def);
        TrackAnalytics("reset");
        ReloadVisuals?.Invoke();
    }
}

public class NumberPlayerDataSetting : TypedPlayerDataSetting<int>
{
    public NumberPlayerDataSetting(string name, string icon, int def, Func<int> getter, Action<int> setter)
        : base(name, icon, def, getter, setter) {}

    private static bool _isShown;

    public static void ShowPopup(PopupScreen screen, int def, Action<int> callback, string title="Edit Value")
    {
        screen.ShowSetValuePopup(title, "The new value to set.", new Action<int>(callback), def);
        _isShown = true;
    }
    
    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        ShowPopup(screen, Getter(), n =>
        {
            Setter(n);
            TrackAnalytics();
            ReloadVisuals?.Invoke();
        });
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteNumberValue(Getter());
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        Setter(reader.GetInt32());
    }

    [HarmonyPatch(typeof(Popup), nameof(Popup.ShowPopup))]
    // ReSharper disable once InconsistentNaming
    internal class Popup_ShowPopup
    {
        [HarmonyPrefix]
        internal static void Prefix()
        {
            if (!_isShown) return;
            _isShown = false;

            PopupScreen.instance.gameObject.GetComponentInChildren<NK_TextMeshProInputField>().characterLimit = 9;
        }
    }
}

public class KonFuzePlayerDataSetting : NumberPlayerDataSetting
{
    public KonFuzePlayerDataSetting(string name, string icon, int def, Func<KonFuze> supplier)
        : base(name, icon, def, () => supplier().ValueInt, t => supplier().Value = t) {}
}

public class ReflectedKonFuzePlayerDataSetting : NumberPlayerDataSetting
{
    private readonly string _id;

    public ReflectedKonFuzePlayerDataSetting(string id, string name, string icon,
        params (Func<object?> Owner, PropertyInfo Prop)[] targets)
        : base(name, icon, 0,
            () => targets[0].Owner() is { } o ? (targets[0].Prop.GetValue(o) as KonFuze)?.ValueInt ?? 0 : 0,
            t =>
            {
                foreach (var (owner, prop) in targets)
                {
                    if (owner() is not { } o) continue;
                    if (prop.GetValue(o) is KonFuze konFuze) konFuze.Value = t;
                    else prop.SetValue(o, new KonFuze_NoShuffle(t));
                }
            })
    {
        _id = id;
    }

    public override string GetId() => _id;
}


public class BoolPlayerDataSetting : TypedPlayerDataSetting<bool>
{
    public BoolPlayerDataSetting(string name, string icon, bool def, Func<bool> getter, Action<bool> setter) : base(name, icon, def, getter, setter)
    {
    }

    public static void ShowPopup(PopupScreen screen, bool def, Action<bool> callback)
    {
        var value = def;
        var popupBody = screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Edit Value", "The new value to set.",
            new Action(() => callback(value)), "Ok", new Action(() => {}), "Cancel",
            Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey).WaitForCompletion().FindObject("Body");
                        
        popupBody.AddModHelperComponent(
            ModHelperCheckbox.Create(new Info("Checkbox", 0, -275, 200),
                value, VanillaSprites.SmallSquareDarkInner,
                new Action<bool>(b => value = b)));

        var spacer = popupBody.transform.parent.gameObject.AddModHelperPanel(new Info("Spacer", 200));
        spacer.transform.MoveAfterSibling(popupBody.transform, true);
    }
    
    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        ShowPopup(screen, Getter(), value =>
        {
            Setter(value);
            TrackAnalytics();
            ReloadVisuals?.Invoke();
        });
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteBooleanValue(Getter());
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        Setter(reader.GetBoolean());
    }
}

public class ArtifactPlayerDataSetting : BoolPlayerDataSetting
{
    private readonly ArtifactModelBase _artifact;

    public ArtifactPlayerDataSetting(ArtifactModelBase artifact) : base(
        LocalizationManager.Instance.Format(artifact.nameLocKey,
            artifact.tier < Rarities.Length ? Rarities[artifact.tier] : ""),
        "", false, () => Game.Player.Data.legendsData.unlockedStarterArtifacts.Contains(artifact.ArtifactName),
        t =>
        {
            if (t) Game.Player.Data.legendsData.unlockedStarterArtifacts.Add(artifact.ArtifactName);
            else Game.Player.Data.legendsData.unlockedStarterArtifacts.Remove(artifact.ArtifactName);
        })
    {
        _artifact = artifact;
    }

    private static readonly string[] Rarities = { "Common", "Rare", "Legendary" };

    public override ModHelperImage GetIcon()
    {
        var frame = ModHelperImage.Create(new Info("Icon")
        {
            X = -50, Size = 350
        }, GameData.Instance.rogueData.GetArtifactFrameOfType(_artifact.rarityFrameType, _artifact.tier).AssetGUID);
        frame.AddImage(new Info("Icon")
        {
            Size = 350
        }, _artifact.icon.AssetGUID);
        
        return frame;
    }
}

public class PurchasePlayerDataSetting : BoolPlayerDataSetting
{
    private readonly string _id;
    
    private static void AddOneTimePurchaseItem(string id, LootFrom from)
    {
        var purchase = Game.Player.Data.purchase;
        var method = purchase.GetType().GetMethod("AddOneTimePurchaseItem");
        method.Invoke(purchase,
            method.GetParameters().Length == 1 ? new object[] { id } : new object[] { id, from });
    }

    public PurchasePlayerDataSetting(string name, string icon, string id, LootFrom from) : this(name, icon, id, from, null) { }

    public PurchasePlayerDataSetting(string name, string icon, string id, LootFrom from, Action<bool>? setter) : base(
        name, icon, false,
        () => Game.Player.Data.purchase.HasMadeOneTimePurchase(id),
        t =>
        {
            if (t)
            {
                if (!Game.Player.Data.purchase.HasMadeOneTimePurchase(id)) EditPlayerDataMenu.TipsPopup(EditPlayerDataMenu.TipsContext.Purchase);
                AddOneTimePurchaseItem(id, from);
                
            }
            else
            {
                Game.Player.Data.purchase.RemoveOneTimePurchaseItem(new Il2CppStringArray(new[] {id}));
            }
            setter?.Invoke(t);
        })
    {
        _id = id;
    }

    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        if (!Getter())
        {
            screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Are you Sure?",
                "Ninja Kiwi is an incredible company, making great games at low prices. Please consider supporting them if at all possible.",
                new Action(() =>
                {
                    screen.ShowStorePopup(false, GameData.Instance.storeItems.GetProduct(_id),
                        new Action(() => ReloadVisuals?.Invoke()));
                }), "I will!",
                new Action(() => base.ShowEditValuePopup(screen)), "I can't :(",
                Popup.TransitionAnim.Scale, PopupScreen.BackGround.GreyNonDismissable);
        }
        else base.ShowEditValuePopup(screen);
    }

    public override string GetId()
    {
        return _id;
    }
}

public class MapPlayerDataSetting : PlayerDataSetting
{
    private readonly MapDetails _details;
    private readonly MapInfo _map;
    private readonly bool _coop;

    public MapPlayerDataSetting(MapDetails details, MapInfo map, bool coop) : base(LocalizationManager.Instance.Format(details.id), details.mapSprite.AssetGUID)
    {
        _details = details;
        _map = map;
        _coop = coop;
    }

    private static readonly Dictionary<string, string[]> Difficulties = new()
    {
        { "Easy", new[] {"Standard", "PrimaryOnly", "Deflation"} },
        { "Medium", new[] {"Standard", "MilitaryOnly", "Reverse", "Apopalypse"} },
        { "Hard", new[] {"Standard", "MagicOnly", "AlternateBloonsRounds", "DoubleMoabHealth", "HalfCash", "Impoppable", "Clicks" } }
    };

    private const float MapIconWidthToHeightRatio = 532f / 826f;

    public Action? ReloadAllVisuals
    {
        private get;
        set;
    }

    public override ModHelperImage GetIcon()
    {
        var image = ModHelperImage.Create(new Info("IconBorder")
        {
            X = -50, Width = 350, Height = 350 * MapIconWidthToHeightRatio
        }, VanillaSprites.MainBgPanel);
        
        var mask = image.AddImage(new Info("Mask")
        {
            Width = 295, Height = 295 * MapIconWidthToHeightRatio
        }, VanillaSprites.MainBgPanel);
        mask.gameObject.AddComponent<Mask>();

        mask.AddImage(new Info("Icon")
        {
            Width = 325, Height = 325 * MapIconWidthToHeightRatio
        }, Icon);
        
        if (Game.Player.Data.mapInfo.GetBestSocialRound(_details.id, out var difficulty, out var round))
        {
            var bestRound = image.AddPanel(new Info("BestRound")
            {
                X = mask.RectTransform.rect.width/2-15,
                Y = mask.RectTransform.rect.height/2-30,
            }, null, null);
            bestRound.AddImage(new Info("Medal", 150), $"MapMedals[Medal{MEDALS[difficulty]}]");
            bestRound.AddText(new Info("Label", 575)
            {
                Y = 18
            }, round.ToString(), 60);
        }

        return image;
    }

    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        ModHelperTable? settings = null;
        Action<char>? tabListener = null;

        var affectedValue = 0;

        var popup = screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Edit Value", 
            "Edit each game-mode's settings",
            new Action(() =>
            {
                for (var i = 1; i < settings!.RowCount; i++)
                {
                    var row = settings.GetRow(i);
                    
                    var difficulty = row.name.Split("/")[0];
                    var mode = Difficulties[difficulty][int.Parse(row.name.Split("/")[1])];

                    var wins = int.Parse(row.GetDescendent<ModHelperInputField>("WinCount").CurrentValue[..^1]);
                    var bestRound = int.Parse(row.GetDescendent<ModHelperInputField>("BestRound").CurrentValue[..^1]);
                    var noExit = row.GetDescendent<ModHelperCheckbox>("NoExit").CurrentValue;


                    foreach (var mapMode in (affectedValue switch
                             {
                                 0 => new[] { _details }.ToList(),
                                 1 => GameData.Instance.mapSet.GetStandardMapsForDifficulty(_details.difficulty).ToList(),
                                 2 => GameData.Instance.mapSet.StandardMaps.ToList(),
                                 _ => new List<MapDetails>()
                             }).Select(m =>
                                 Game.Player.Data.mapInfo.GetMap(m.id).GetOrCreateDifficulty(difficulty)
                                     .GetOrCreateMode(mode, _coop))) 
                    {
                        mapMode.timesCompleted = wins;
                        mapMode.bestRound = bestRound;
                        mapMode.completedWithoutLoadingSave = noExit;
                    }
                }

                TrackAnalytics();
                ReloadAllVisuals?.Invoke();
            }), "Ok", new Action(() => { Keyboard.current.remove_onTextInput(tabListener!); }), "Cancel",
            Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey).WaitForCompletion().FindObject("Layout");
        
        settings = popup.AddModHelperComponent(ModHelperTable.Create(
            new Info("MapSettings", 1750, 700), 4,
            VanillaSprites.InsertPanelWhiteRound, 70, new[] { 5, 4, 4, 4 },
            60, 150, new RectOffset { top = 22, left = 35, right = 35 }));

        settings.Background.color = new Color(0.29f, 0.51f, 0.81f);
        settings.transform.MoveAfterSibling(popup.FindObject("Body").transform, true);

        settings.SetValue(0, 1, ModHelperText.Create(new Info("Text"), "Wins", 65));
        settings.SetValue(0, 2, ModHelperText.Create(new Info("Text"), "Best Round", 65));
        settings.SetValue(0, 3, ModHelperText.Create(new Info("Text"), "Exitless", 65));

        ModHelperInputField? selectedInput = null;
        tabListener = c =>
        {
            if (c != 9) return;

            try
            {
                var idx = (selectedInput == null ? 0 : selectedInput.GetComponentInParent<ModHelperTableRow>().Row) +
                          (Keyboard.current.shiftKey.isPressed ? -1 : 1);
                if (idx < 1 || idx >= settings.RowCount) return;

                settings.GetRow(idx).GetComponentInChildren<ModHelperInputField>()?.InputField.Select();
                settings.ScrollTo(idx);
            }
            catch (Il2CppException) // popup probably closed, remove listener
            {
                Keyboard.current.remove_onTextInput(tabListener);
            }
        };
        Keyboard.current.add_onTextInput(tabListener);
        
        var difficulties = new[] { "Bronze", "Silver", "Gold", "Impoppable" };
        var row = 1;
        
        for (var i = 0; i < difficulties.Length; i++)
        {
            var difficulty = difficulties[i];
            var chimps = difficulty == "Impoppable";
            for (var k = 0; k < (chimps ? 2 : i+3); k++)
            {
                var difficultyEntry = Difficulties.ToArray()[i - (chimps ? 1 : 0)];

                var modeIdx = k + (chimps ? 5 : 0);
                var name = $"{difficultyEntry.Key}/{modeIdx}";
                var modeName = k == 0 && !chimps ? difficultyEntry.Key :
                        $"Mode {difficultyEntry.Value[modeIdx]}";

                var modeInfo = _map.GetOrCreateDifficulty(difficultyEntry.Key)
                    .GetOrCreateMode(difficultyEntry.Value[modeIdx], _coop);

                var medalName = $"{difficulty}{(k > 0 ? chimps ? modeInfo.completedWithoutLoadingSave ? "Hematite" : "Ruby" : $"0{k}" : "")}";

                var medal = ModHelperPanel.Create(new Info("MedalAndName", InfoPreset.Flex),
                    layoutAxis: RectTransform.Axis.Horizontal, spacing: 5);
                medal.AddText(new Info("Name", InfoPreset.Flex),
                    LocalizationManager.Instance.Format(modeName), k == 0 ? 65 : 45);
                var medalImage = medal.AddImage(new Info("Medal", k == 0 ? 135 : 125), $"MapMedals[Medal{medalName}]");

                var input = ModHelperInputField.Create(new Info("WinCount"),
                    modeInfo.timesCompleted.ToString(), VanillaSprites.BlueInsertPanelRound, null,
                    60, TMP_InputField.CharacterValidation.Digit);
                input.InputField.onSelect.AddListener(new Action<string>(_ =>
                {
                    selectedInput = input;
                }));
                input.InputField.onDeselect.AddListener(new Action<string>(_ =>
                {
                    selectedInput = null;
                }));
                
                settings.SetValue(row, 0, medal);
                settings.SetValue(row, 1, input);
                
                settings.SetValue(row, 2, ModHelperInputField.Create(new Info("BestRound"),
                    modeInfo.bestRound.ToString(), VanillaSprites.BlueInsertPanelRound, null,
                    60, TMP_InputField.CharacterValidation.Digit));

                var isClicks = k > 0 && chimps;
                settings.SetValue(row, 3, ModHelperCheckbox.Create(new Info("NoExit", 100),
                    modeInfo.completedWithoutLoadingSave, VanillaSprites.SmallSquareDarkInner,
                    new Action<bool>(b =>
                    {
                        if (isClicks)
                        {
                            medalImage.Image.SetSprite($"MapMedals[MedalImpoppable{(b ? "Hematite" : "Ruby")}]");
                        }
                    })));

                settings.GetRow(row).name = name;
                
                if (i != 0 && k == 0)
                {
                    var spacing = ModHelperPanel.Create(new Info("Spacing") { Height = 20 });
                    
                    var line = spacing.AddPanel(new Info("HorizontalLine",
                        settings.RectTransform.rect.width - 200, 5));
                    line.AddComponent<Image>().color = new Color(0.39f, 0.61f, 0.91f);
                    
                    spacing.SetParent(settings.GetRow(row).parent);
                    spacing.transform.SetSiblingIndex(
                            settings.GetRow(row).transform.GetSiblingIndex());
                }

                row++;
            }
        }
        
        var affected = popup.AddModHelperPanel(new Info("Affected", 1500, 125),
            null, RectTransform.Axis.Horizontal);
        affected.AddText(new Info("Label", 575), "Affected Map(s): ", 60);
        affected.AddDropdown(new Info("Options", 790, 125),
            new[] { "Current Map", $"All {_details.difficulty} Maps", "All Maps" }.ToIl2CppList(), 400,
            new Action<int>(value =>
            {
                affectedValue = value;
            }), VanillaSprites.BlueInsertPanelRound, 50);
        affected.transform.MoveAfterSibling(settings.transform, true);

        popup.AddModHelperPanel(new Info("Spacing", 120)).
            transform.MoveAfterSibling(settings.transform, true);
        
        popup.AddModHelperPanel(new Info("Spacing", 90)).
            transform.MoveAfterSibling(affected.transform, true);
        
        var text = popup.AddModHelperComponent(ModHelperText.Create(new Info("HintText", settings.RectTransform.rect.width, 100),
            "Press TAB to navigate quickly!", 50));
        text.Text.font = Fonts.Btd6FontBody;
        text.transform.MoveAfterSibling(popup.FindObject("Body").transform, true);
    }

    private static readonly Dictionary<string, string> MEDALS = new()
    {
        { "Easy", "Bronze" },
        { "Medium", "Silver" },
        { "Hard", "Gold" },
        { "Impoppable", "Impoppable" }
    };

    private static string MedalPanelName(string difficulty)
    {
        return $"{(difficulty == "Impoppable" ? "Hard" : difficulty)}/{MEDALS[difficulty]}";
    }
    
    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("Medals", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 215);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        var easy = panel.AddPanel(new Info("Easy/Bronze"));
        easy.Add(CreateMedal("Standard"));
        easy.Add(CreateMedal("PrimaryOnly", -70.5f, -60.1f));
        easy.Add(CreateMedal("Deflation", 56.8f, -52));

        var medium = panel.AddPanel(new Info("Medium/Silver")
        {
            Y = 20
        });
        medium.Add(CreateMedal("Standard"));
        medium.Add(CreateMedal("MilitaryOnly", -57, -69));
        medium.Add(CreateMedal("Reverse", 60, -56));
        medium.Add(CreateMedal("Apopalypse", 0, -96));

        var hard = panel.AddPanel(new Info("Hard/Gold"));
        hard.Add(CreateMedal("Standard"));
        hard.Add(CreateMedal("MagicOnly", -75, -1));
        hard.Add(CreateMedal("AlternateBloonsRounds", 73, 5));
        hard.Add(CreateMedal("DoubleMoabHealth", -45, -73));
        hard.Add(CreateMedal("HalfCash", 48, -65));

        var impoppable = panel.AddPanel(new Info("Hard/Impoppable")
        {
            Y = 15
        });
        impoppable.Add(CreateMedal("Impoppable"));
        impoppable.Add(CreateMedal("Clicks", 55, -78));
        // TODO: medium and impoppable medals aren't higher, despite their `Info`s

        FillInMedals(panel);

        return panel;
    }

    public override void ResetToDefault()
    {
        if (_map.difficult == null) return;
        
        foreach (var difficulty in _map.difficult)
        {
            foreach (var mode in _coop ? difficulty.Value.coopModes : difficulty.Value.modes)
            {
                mode.Value.timesCompleted = 0;
                mode.Value.bestRound = 0;
                mode.Value.completedWithoutLoadingSave = false;
            }
        }

        TrackAnalytics("reset");
        ReloadVisuals?.Invoke();
    }
    
    private MapModeInfo? GetModeInfo(Component medal)
    {
        return _map.GetDifficulty(medal.transform.parent.name.Split("/")[0])?.
            GetMode(medal.name, _coop);
    }

    private void FillInMedals(Component medals)
    {
        foreach (var medal in medals.GetComponentsInChildren<Image>())
        {
            var mode = GetModeInfo(medal);
            if (mode == null || mode.timesCompleted == 0) continue;

            var medalIdx = medal.transform.GetSiblingIndex();
            var medalSuffix = medal.transform.parent.name.Split("/")[1] +
                (medal.name == "Clicks" ? // Chimps
                    mode.completedWithoutLoadingSave ? "Hematite" : "Ruby" :
                    medalIdx > 0 ? "0" + medalIdx : "");

            var newSize = medalIdx == 0 ? 180 : 120;
            medal.rectTransform.sizeDelta = new Vector2(newSize, newSize);

            medal.color = Color.white; // reset the colors from the stars
            medal.SetSprite($"MapMedals[Medal{medalSuffix}]");
        }
    }
    
    private static ModHelperImage CreateMedal(string name, float xMod = 0, float yMod = 0)
    {
        var primary = xMod == 0 && yMod == 0;
        var img =  ModHelperImage.Create(new Info(name, primary ? 100 : 40) {
            X = xMod, Y = yMod
        }, primary ? VanillaSprites.MedalEmpty : VanillaSprites.GlowyStarUi);
    
        img.Image.color = new Color(0.6887f, 0.5375f, 0.3476f);
        
        // TODO: maybe make the stars appear behind the main medal?
        
        return img;
    }
    
    public override string GetId()
    {
        return _details.id+(_coop ? "_coop" : "");
    }
    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (var difficulty in Difficulties.Keys)
        {
            writer.WriteStartObject(difficulty);
            foreach (var mode in Difficulties[difficulty])
            {
                var info = _map.GetOrCreateDifficulty(difficulty).GetOrCreateMode(mode, _coop);
                
                writer.WriteStartObject(mode);
                writer.WriteNumber("timesCompleted", info.timesCompleted);
                writer.WriteBoolean("completedWithoutLoadingSave", info.completedWithoutLoadingSave);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;
            
            var difficulty =  reader.GetString()!;

            reader.Read(); // start object
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) break;

                var mode = reader.GetString()!;
                var info = _map.GetOrCreateDifficulty(difficulty).GetOrCreateMode(mode, _coop);
                
                reader.Read(); // start object
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject) break;

                    var variable = reader.GetString()!;
                    reader.Read();
                    switch (variable)
                    {
                        case "timesCompleted":
                            info.timesCompleted = reader.GetInt32();
                            break;
                        case "completedWithoutLoadingSave":
                            info.completedWithoutLoadingSave = reader.GetBoolean();
                            break;
                    }
                }
            }
        }
    }
}

public class RankPlayerDataSetting : PlayerDataSetting
{
    private readonly Func<Btd6Player> _getPlayer;

    public RankPlayerDataSetting(Func<Btd6Player> getPlayer) : base("Rank", "")
    {
        _getPlayer = getPlayer;
    }

    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("XP", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 50);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        panel.AddImage(new Info("PlayerRank", 250), VanillaSprites.PlayerXPIcon)
            .AddText(new Info("PlayerRankText", 250), _getPlayer().Data.rank.ValueInt.ToString(), 50);
        
        panel.AddImage(new Info("VeteranRank", 250), VanillaSprites.VeteranXPIcon)
            .AddText(new Info("VeteranRankText", 250), _getPlayer().Data.rank.ValueInt == GameData.Instance.rankInfo.GetMaxRank() ? _getPlayer().Data.veteranRank.ValueInt.ToString() : "0", 50);

        return panel;
    }

    public override ModHelperImage GetIcon()
    {
        return ModHelperImage.Create(new Info("Icon")
        {
            X = -50, Size = 350
        }, _getPlayer().Data.rank.ValueInt == GameData.Instance.rankInfo.GetMaxRank() ? VanillaSprites.VeteranXPIcon : VanillaSprites.PlayerXPIcon);        
    }

    public static int GetXpProgress()
    {
        var rankInfo = GameData.Instance.rankInfo;

        var border = rankInfo.GetRankInfo(rankInfo.GetMaxRank() - 1).totalXpNeeded;
        return (int) (Game.Player.Data.xp.ValueInt < border
            ? Game.Player.Data.xp.ValueLong - rankInfo.GetRankInfo(Game.Player.Data.rank.ValueInt - 1).totalXpNeeded
            : Game.Player.Data.veteranXp.ValueLong % rankInfo.xpNeededPerVeteranRank);
    }

    public static void SetXpProgress(int t)
    {
        var rankInfo = GameData.Instance.rankInfo;

        var border = rankInfo.GetRankInfo(rankInfo.GetMaxRank() - 1).totalXpNeeded;
        if (Game.Player.Data.xp.ValueLong < border)
        {
            var raw = rankInfo.GetRankInfo(Game.Player.Data.rank.ValueInt-1).totalXpNeeded + t;
            var xp = Math.Min(raw, border);
            var veteran = Math.Max(raw-border, 0);
            Game.Player.Data.xp.Value = xp;
            Game.Player.Data.veteranXp.Value += veteran;
        }
        else
        {
            Game.Player.Data.veteranXp.Value = (long)(Game.Player.Data.veteranXp.ValueLong/rankInfo.xpNeededPerVeteranRank)*rankInfo.xpNeededPerVeteranRank + t;
        }

        var xpCounter = Game.Player.Data.xp.ValueLong;
        var rank = 1;
        do xpCounter -= rankInfo.GetXpDiffForRankFromPrev(rank);
        while (xpCounter >= 0 && ++rank < rankInfo.GetMaxRank());

        Game.Player.Data.rank = rank;
        Game.Player.Data.veteranRank.Value = rank == rankInfo.GetMaxRank() ? 1 + (long)(Game.Player.Data.veteranXp.ValueLong / rankInfo.xpNeededPerVeteranRank) : 0;
    }
    
    private void SetValue(int n)
    {
        _getPlayer().Data.seenVeteranRankInfo = true;
                
        var rankInfo = GameData.Instance.rankInfo;

        var rank = Math.Min(n, rankInfo.GetMaxRank());
        var veteranRank = Math.Max(n - rankInfo.GetMaxRank(), 0);

        var xp = n < GetRawValue() ? 0 : GetXpProgress();
        
        _getPlayer().Data.rank.Value = rank;
        _getPlayer().Data.veteranRank.Value = rank == rankInfo.GetMaxRank() ? veteranRank + 1 : 0;
        
        _getPlayer().Data.xp.Value = rankInfo.GetRankInfo(rank-1).totalXpNeeded + xp;
        _getPlayer().Data.veteranXp.Value = (long) veteranRank * rankInfo.xpNeededPerVeteranRank + xp;
    }

    private int GetRawValue() => _getPlayer().Data.rank.ValueInt + (_getPlayer().Data.rank.ValueInt == GameData.Instance.rankInfo.GetMaxRank() ? _getPlayer().Data.veteranRank.ValueInt - 1 : 0);

    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        screen.ShowSetValuePopup("Edit Value", $"The new value to set.\nRanks above {GameData.Instance.rankInfo.GetMaxRank()} will be converted to veteran ranks.",
            new Action<int>(n =>
            {
                SetValue(n);
                TrackAnalytics();
                ReloadVisuals?.Invoke();
            }), GetRawValue());
    }

    public override void ResetToDefault()
    {
        _getPlayer().Data.rank.Value = _getPlayer().Data.veteranRank.Value = _getPlayer().Data.xp.Value = _getPlayer().Data.veteranXp.Value = 0;
        _getPlayer().CheckAndCorrectLevelBasedOnPlayerXp();

        TrackAnalytics("reset");
        ReloadVisuals?.Invoke();
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteNumberValue(GetRawValue());
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        SetValue(reader.GetInt32());
    }
}

public class HeroPlayerDataSetting : BoolPlayerDataSetting
{
    private Il2CppSystem.Collections.Generic.Dictionary<string, KonFuze> Dict =>
        Game.Player.Data.analyticsKonFuze.basicStats.heroesPlacedByName;

    private KonFuze? Get() => Dict.TryGetValue(_hero.name, out var stats) ? stats : null;

    private KonFuze GetOrCreate()
    {
        var stats = Get();
        if (stats != null) return stats;
        
        return Dict[_hero.name] = new KonFuze_NoShuffle();
    }
    
    private readonly SkinData _hero;
    
    public HeroPlayerDataSetting(SkinData hero) : base(LocalizationManager.Instance.Format(hero.name), hero.icon.AssetGUID,
        false, () => Game.Player.Data.unlockedHeroes.Contains(hero.name),
        val =>
        {
            if (val) Game.Player.Data.unlockedHeroes.Add(hero.name);
            else Game.Player.Data.unlockedHeroes.Remove(hero.name);
        })
    {
        _hero = hero;
    }

    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 100);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        panel.AddButton(new Info("OpenStats", 335, 160), VanillaSprites.GreenBtnLong,
            new Action(() => PopupScreen.instance.SafelyQueue(screen =>
                {
                    NumberPlayerDataSetting.ShowPopup(screen, Get()?.ValueInt ?? 0, t =>
                    {
                        GetOrCreate().Value = t;
                        TrackAnalytics("stats");
                    }, "Times Placed");
                })
            )).AddText(new Info("Text", 300, 100), "Edit Stats", 40);
        
        var text = base.GetValue();
        text.SetInfo(new Info("ValueText", 320));
        panel.Add(text);

        return panel;
    }
    
    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("enabled", Getter());

        var stat = Get();
        if (stat != null) writer.WriteNumber("timesPlaced", stat.ValueLong);
        
        writer.WriteEndObject();
    }

    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "enabled":
                {
                    reader.Read();
                    Setter(reader.GetBoolean());
                    break;
                }
                case "timesPlaced":
                {
                    reader.Read();
                    GetOrCreate().Value = reader.GetInt64();
                    break;
                }
            }
        }
    }

    public override void ResetToDefault()
    {
        Dict.Remove(_hero.name);
        base.ResetToDefault();
    }
}

public class TowerPlayerDataSetting : NumberPlayerDataSetting
{
    private static readonly PropertyInfo[] StatProperties = typeof(NamedMonkeyStats)
        .GetProperties().Where(p => p.PropertyType == typeof(KonFuze) && p.CanWrite).ToArray();

    private const string PLACED_NAME = "timesPlaced";
    
    private Il2CppSystem.Collections.Generic.Dictionary<string, NamedMonkeyStats> Dict =>
        _getPlayer().Data.analyticsKonFuze.basicStats.towerSpecificStats;
    private Il2CppSystem.Collections.Generic.Dictionary<string, KonFuze> PlacedDict =>
        _getPlayer().Data.analyticsKonFuze.basicStats.towersPlacedByBaseName;
    
    private NamedMonkeyStats? Get() => Dict.TryGetValue(_tower.towerId, out var stats) ? stats : null;

    private NamedMonkeyStats GetOrCreate()
    {
        var stats = Get();
        if (stats != null) return stats;
        
        stats = new NamedMonkeyStats(_tower.towerId) { baseTower = _tower.towerId };
        Dict[_tower.towerId] = stats;
        return stats;
    }
    
    private long GetProp(NamedMonkeyStats? stats, PropertyInfo prop) 
    {
        if (prop.Name == PLACED_NAME)
        {
            return PlacedDict.TryGetValue(_tower.towerId, out var konfuze) ? konfuze.ValueLong : 0;
        }

        return ((KonFuze?)prop.GetValue(stats))?.ValueLong ?? 0;

    }

    private void SetProp(NamedMonkeyStats stats, PropertyInfo prop, long value)
    {
        if (prop.Name == PLACED_NAME)
        {
            var dict = PlacedDict;
            if (!dict.TryGetValue(_tower.towerId, out var konfuze)) konfuze = dict[_tower.towerId] = new KonFuze_NoShuffle();
            konfuze.Value = value;
        }
        
        if (prop.GetValue(stats) is KonFuze konFuze) konFuze.Value = value;
        else prop.SetValue(stats, new KonFuze_NoShuffle(value));
    }
    
    private readonly TowerDetailsModel _tower;
    private readonly Func<Btd6Player> _getPlayer;

    public TowerPlayerDataSetting(TowerDetailsModel tower, Func<Btd6Player> getPlayer) : base(LocalizationManager.Instance.Format(tower.towerId),
        tower.GetTower().portrait.GetGUID(), 0,
        () => getPlayer().Data.towerXp.ContainsKey(tower.towerId) ? getPlayer().Data.towerXp[tower.towerId].ValueInt : 0,
        t =>
        {
            var data = getPlayer().Data;
            if (!data.towerXp.ContainsKey(tower.towerId))
            {
                data.towerXp[tower.towerId] = new KonFuze_NoShuffle(t);
            }
            else
            {
                data.towerXp[tower.towerId].Value = t;
            }
        })
    {
        _tower = tower;
        _getPlayer = getPlayer;
    }

    private IEnumerable<string> GetAllUpgrades()
    {
        var model = Game.instance.model;

        var upgrades = model.GetTower(_tower.towerId, pathOneTier: 5).appliedUpgrades
            .Concat(model.GetTower(_tower.towerId, pathTwoTier: 5).appliedUpgrades)
            .Concat(model.GetTower(_tower.towerId, pathThreeTier: 5).appliedUpgrades);
            // .Append(_tower.towerId+" Paragon");

        var paragon = model.GetParagonUpgrade(_tower.towerId);
        return paragon != null ? upgrades.Append(paragon.name) : upgrades;
    }

    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 100);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        if (GetAllUpgrades().Any(u => !_getPlayer().HasUpgrade(u)))
        {
            panel.AddButton(new Info("UnlockUpgrades", 335, 160), VanillaSprites.GreenBtnLong,
                new Action(() =>
                {
                    foreach (var upgrade in GetAllUpgrades())
                    {
                        _getPlayer().Data.acquiredUpgrades.Add(upgrade);
                    }

                    TrackAnalytics("unlock_upgrades");
                    ReloadVisuals?.Invoke();
                })).AddText(new Info("Text", 300, 100), "Unlock All Upgrades", 40);
        }
        else
        {
            panel.AddPanel(new Info("Spacing", 335));
        }
        
        Action<char>? tabListener = null;
        
        panel.AddButton(new Info("OpenStats", 335, 160), VanillaSprites.GreenBtnLong,
            new Action(() => PopupScreen.instance.SafelyQueue(screen =>
                {
                    var stats = GetOrCreate();
                    
                    ModHelperTable? settings = null;
                    var popup = screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Edit Value",
                        "Edit each game-mode's settings", new Action(() =>
                        {
                            for (var r = 0; r < StatProperties.Length; r++)
                            {
                                var row = settings!.GetRow(r);
                                
                                var prop = StatProperties[r];
                                var value = long.Parse(row.GetComponentInChildren<ModHelperInputField>(true).CurrentValue[..^1]);

                                SetProp(stats, prop, value);
                            }
                            
                            TrackAnalytics("stats");
                        }), "Ok", new Action(() => { Keyboard.current.remove_onTextInput(tabListener!); }), "Cancel",
                        Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey).WaitForCompletion().FindObject("Layout");
                    
                    settings = popup.AddModHelperComponent(ModHelperTable.Create(
                        new Info("Stat Settings", 1750, 700), 2,
                        VanillaSprites.InsertPanelWhiteRound, 70, new[] { 1, 1 },
                        60, 150, new RectOffset { top = 35, left = 50, right = 50 }));

                    settings.Background.color = new Color(0.29f, 0.51f, 0.81f);
                    settings.transform.MoveAfterSibling(popup.FindObject("Body").transform, true);
                    
                    ModHelperInputField? selectedInput = null;
                    tabListener = c =>
                    {
                        if (c != 9) return;

                        try
                        {
                            var idx = (selectedInput == null ? 0 : selectedInput.GetComponentInParent<ModHelperTableRow>().Row) +
                                      (Keyboard.current.shiftKey.isPressed ? -1 : 1);
                            if (idx < 1 || idx >= settings.RowCount) return;

                            settings.GetRow(idx).GetComponentInChildren<ModHelperInputField>()?.InputField.Select();
                            settings.ScrollTo(idx);
                        }
                        catch (Il2CppException) // popup probably closed, remove listener
                        {
                            Keyboard.current.remove_onTextInput(tabListener);
                        }
                    };
                    Keyboard.current.add_onTextInput(tabListener);
                    
                    for (var r = 0; r < StatProperties.Length; r++)
                    {
                        var prop = StatProperties[r];
                        var value = GetProp(stats, prop);
                        
                        var spaced = Regex.Replace(prop.Name, @"([a-z])([A-Z])|([A-Z])([A-Z][a-z])", "$1$3 $2$4");
                        var name = char.ToUpper(spaced[0]) + spaced[1..];

                        var input = ModHelperInputField.Create(new Info("Value"), value.ToString(),
                            VanillaSprites.BlueInsertPanelRound, null, 60,
                            TMP_InputField.CharacterValidation.Digit);
                        
                        settings.SetValue(r, 0, ModHelperText.Create(new Info("Text"), name, 65));
                        settings.SetValue(r, 1, input);
                        
                        input.InputField.onSelect.AddListener(new Action<string>(_ =>
                        {
                            selectedInput = input;
                        }));
                        input.InputField.onDeselect.AddListener(new Action<string>(_ =>
                        {
                            selectedInput = null;
                        }));
                    }
                    
                    popup.AddModHelperPanel(new Info("Spacing", 90)).
                        transform.MoveAfterSibling(settings.transform, true);
        
                    var text = popup.AddModHelperComponent(ModHelperText.Create(new Info("HintText", settings.RectTransform.rect.width, 100),
                        "Press TAB to navigate quickly!", 50));
                    text.Text.font = Fonts.Btd6FontBody;
                    text.transform.MoveAfterSibling(popup.FindObject("Body").transform, true);
                })
            )).AddText(new Info("Text", 300, 100), "Edit Stats", 40);
        
        var text = base.GetValue();
        text.SetInfo(new Info("ValueText", 320));
        panel.Add(text);

        return panel;
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("xp", Getter());
        
        writer.WriteStartObject("upgrades");
        foreach (var upgrade in GetAllUpgrades())
        {
            writer.WriteBoolean(upgrade, _getPlayer().HasUpgrade(upgrade));
        }
        writer.WriteEndObject();
        
        var stats = Get();
        if (stats != null)
        {
            writer.WriteStartObject("stats");
            foreach (var property in StatProperties)
            {
                writer.WriteNumber(property.Name, GetProp(stats, property));
            }
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "xp":
                {
                    reader.Read();
                    Setter(reader.GetInt32());
                    break;
                }
                case "upgrades":
                {
                    reader.Read(); // start obj
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject) break;
                        
                        var upgrade = reader.GetString();
                        reader.Read();
                        var unlocked = reader.GetBoolean();

                        if (unlocked) _getPlayer().Data.acquiredUpgrades.Add(upgrade);
                        else _getPlayer().Data.acquiredUpgrades.Remove(upgrade);
                    }
                    break;
                }
                case "stats":
                {
                    var stats = GetOrCreate();
                    
                    reader.Read(); // start obj
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject) break;

                        var stat = reader.GetString();
                        reader.Read();
                        var value = reader.GetInt64();
                        
                        var property = StatProperties.FirstOrDefault(p => p.Name == stat);
                        if (property == null) continue;

                        SetProp(stats, property, value);
                    }
                    break;
                }
            }
        }
    }

    public override void ResetToDefault()
    {
        Dict.Remove(_tower.towerId);
        PlacedDict.Remove(_tower.towerId);
        base.ResetToDefault();
    }

    public override string GetId()
    {
        return _tower.towerId;
    }
}

public class MonkeyKnowledgePlayerDataSetting : KonFuzePlayerDataSetting
{
    public MonkeyKnowledgePlayerDataSetting(string name, string icon, int def, Func<KonFuze> supplier) : base(name, icon, def, supplier) { }
    
    protected override ModHelperComponent GetValue()
    {
        if (Game.instance.model.allKnowledge.All(knowledge =>
                Game.Player.Data.acquiredKnowledge.Contains(knowledge.name))) return base.GetValue();
        
        var panel = ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 25);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        panel.AddPanel(new Info("Spacing") { Flex = 2 });
        
        panel.AddPanel(new Info("Button") { Flex = 1 })
            .AddButton(new Info("AddAll", 290, 140), VanillaSprites.GreenBtnLong, 
                new Action(() =>
                {
                    foreach (var knowledge in Game.instance.model.allKnowledge)
                    {
                        Game.Player.Data.acquiredKnowledge.Add(knowledge.name);
                        Game.Player.Data.paidForKnowledge.Add(knowledge.name);
                    }

                    TrackAnalytics("unlock_all");
                    ReloadVisuals?.Invoke();
                }))
            .AddText(new Info("Text", 300, 100), "Unlock All", 45);
        
        panel.AddText(new Info("ValueText") { Flex = 1 },
            Getter()+"", 70)
            .Text.alignment = TextAlignmentOptions.Right;
        
        return panel;
    }

    public override void ResetToDefault()
    {
        Game.Player.Data.acquiredKnowledge.Clear();
        Game.Player.Data.paidForKnowledge.Clear();
        base.ResetToDefault();
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("amt", Getter());
        
        writer.WriteStartObject("knowledge");
        foreach (var knowledge in Game.instance.model.allKnowledge)
        {
            writer.WriteBoolean(knowledge.name, Game.Player.Data.acquiredKnowledge.Contains(knowledge.name));
        }
        writer.WriteEndObject();
        
        writer.WriteEndObject();
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "amt":
                {
                    reader.Read();
                    Setter(reader.GetInt32());
                    break;
                }
                case "knowledge":
                {
                    reader.Read(); // start obj
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject) break;
                        
                        var knowledge = reader.GetString();
                        reader.Read();
                        var unlocked = reader.GetBoolean();

                        if (unlocked) Game.Player.Data.acquiredKnowledge.Add(knowledge);
                        else Game.Player.Data.acquiredKnowledge.Remove(knowledge);
                    }
                    break;
                }
            }
        }
    }
}

public class InstaMonkeyPlayerDataSetting : PlayerDataSetting
{
    private readonly TowerDetailsModel _tower;
    private readonly Func<Btd6Player> _getPlayer;

    public InstaMonkeyPlayerDataSetting(TowerDetailsModel tower, Func<Btd6Player> getPlayer) : base(LocalizationManager.Instance.Format(tower.towerId),
        tower.GetTower().instaIcon.GetGUID())
    {
        _tower = tower;
        _getPlayer = getPlayer;
    }

    private static readonly HashSet<int[]> TierSet = new(new TowerTiersEqualityComparer());
    static InstaMonkeyPlayerDataSetting()
    {
        for (var mainPath = 0; mainPath < 3; mainPath++)
        {
            for (var mainPathTier = 0; mainPathTier <= 5; mainPathTier++)
            {
                        
                for (var crossPath = 0; crossPath < 3; crossPath++)
                {
                    for (var crossPathTier = 0; crossPathTier <= 2; crossPathTier++)
                    {
                        var tiers = new[] { 0, 0, 0 };
                        tiers[crossPath] = crossPathTier;
                        tiers[mainPath] = mainPathTier;

                        TierSet.Add(tiers);
                    }
                }
            }
        }
    }
    
    public void SetAll(int n)
    {
        foreach (var tiers in TierSet) _getPlayer().GetInstaTower(_tower.towerId, tiers).Quantity = n;                    

        ReloadVisuals?.Invoke();
    }
    
    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 25);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        panel.AddButton(new Info("AddAll", 290, 140), VanillaSprites.GreenBtnLong,
            new Action(() =>
            {
                PopupScreen.instance.ShowSetValuePopup("Amount to Add", "Input the number of instas to add of each type.",
                    new Action<int>(n =>
                    {
                        foreach (var tiers in TierSet) _getPlayer().GetInstaTower(_tower.towerId, tiers).Quantity += n;                    

                        TrackAnalytics("add_all");
                        ReloadVisuals?.Invoke();
                    }), 1);
            })).AddText(new Info("Text", 300, 100), "Add All", 45);

        
        panel.AddText(new Info("CountLabel") { Flex = 3 }, 
                "Count:", 60)
            .Text.alignment = TextAlignmentOptions.Right;
        panel.AddText(new Info("CountValue") { Flex = 3 },
            _getPlayer().GetInstaTowerGroupQuanity(_tower.towerId).ToString(), 75)
            .Text.alignment = TextAlignmentOptions.Left;
        
        panel.AddText(new Info("CollectionLabel") { Flex = 5 },
                "Collection:", 60)
            .Text.alignment = TextAlignmentOptions.Right;
        panel.AddText(new Info("CollectionValue") { Flex = 4 },
                $"{_getPlayer().GetInstaTowers(_tower.towerId).Count} / 64", 75)
            .Text.alignment = TextAlignmentOptions.Left;
        
        return panel;
    }

    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        var instas = _getPlayer().Data.instaTowers[_tower.towerId];
        var oldInstas = instas.ToList().Select(t =>
            InstaTowerModel.FromInt32(InstaTowerModel.ToInt32(t)));
        
        var popup = screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Edit Value", "Adjust the tiers of the various\npaths below, then set the quantity.",
            new Action(() =>
            {
                // I have to finagle this bc I don't know how to instantiate Il2Cpp predicates :/
                var towers = instas.ToList();
                towers.RemoveAll(t => t.Quantity == 0);
                _getPlayer().Data.instaTowers[_tower.towerId] = towers.ToIl2CppList();
                
                TrackAnalytics();
                ReloadVisuals?.Invoke();
            }), "Ok", new Action(() =>
            {
                _getPlayer().Data.instaTowers[_tower.towerId] = oldInstas.ToIl2CppList();
            }), "Cancel",
            Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey).WaitForCompletion().FindObject("Layout");

        var currentTiers = new[] {0, 0, 0};

        var sprite = popup.AddModHelperComponent(ModHelperImage.Create(new Info("Sprite", 300),
            ""));
        sprite.transform.MoveAfterSibling(popup.transform.FindChild("Body"), true);

        var tiersPanel = popup.AddModHelperPanel(new Info("Tiers", 1750, 200),
            null, RectTransform.Axis.Horizontal, 75);
        tiersPanel.transform.MoveAfterSibling(sprite.transform, true);

        var input = popup.AddModHelperComponent(ModHelperInputField.Create(
            new Info("Input", 1250, 150), "", VanillaSprites.BlueInsertPanelRound,
            new Action<string>(s =>
            {
                _getPlayer().GetInstaTower(_tower.towerId, currentTiers).Quantity =
                    s == "" ? 0 : int.Parse(s);
            }), 80, TMP_InputField.CharacterValidation.Digit));
        input.transform.MoveAfterSibling(tiersPanel.transform, true);
        
        popup.AddModHelperPanel(new Info("Spacing", 175)).
            transform.MoveAfterSibling(input.transform, true);

        void UpdateArrow(ModHelperButton arrow, bool enabled)
        {
            arrow.Image.color = enabled ? new Color(1, 1, 1) :
                new Color(0.6431f, 0.7255f, 0.8235f);
            arrow.Button.interactable = enabled;
        }
        
        for (var i = 0; i < 3; i++)
        {
            var tierIdx = i; // has to not change for lambdas

            Action? update = null;
            
            var tier = tiersPanel.AddPanel(new Info($"Tier{i+1}", InfoPreset.Flex), null,
                RectTransform.Axis.Horizontal, 15);
            tier.LayoutGroup.childAlignment = TextAnchor.UpperCenter;
            
            tier.AddButton(new Info("Less", 125), VanillaSprites.PrevArrow,
                new Action(() =>
                {
                    currentTiers[tierIdx]--;
                    update!();
                }));
            var number = tier.AddText(new Info("Number", 125), "0", 55);
            tier.AddButton(new Info("More", 125), VanillaSprites.NextArrow,
                new Action(() =>
                {
                    currentTiers[tierIdx]++;
                    update!();
                }));

            update = () =>
            {
                input.InputField.Select();
                
                number.SetText(currentTiers[tierIdx].ToString());
                input.SetText(_getPlayer().GetInstaTower(_tower.towerId, currentTiers).Quantity.ToString());
                sprite.Image.SetSprite(Game.instance.model
                    .GetTower(_tower.towerId, currentTiers[0], currentTiers[1], currentTiers[2])
                    .instaIcon.AssetGUID);

                for (var j = 0; j < tiersPanel.transform.childCount; j++)
                {
                    var tempTiers = (int[]) currentTiers.Clone();
                    
                    tempTiers[j] = currentTiers[j]+1;
                    UpdateArrow(tiersPanel.transform.GetChild(j).FindChild("More").GetComponent<ModHelperButton>(),
                        Game.instance.model.GetTower(_tower.towerId, tempTiers[0], tempTiers[1], tempTiers[2]) != null);
                    
                    tempTiers[j] = currentTiers[j]-1;
                    UpdateArrow(tiersPanel.transform.GetChild(j).FindChild("Less").GetComponent<ModHelperButton>(),
                        Game.instance.model.GetTower(_tower.towerId, tempTiers[0], tempTiers[1], tempTiers[2]) != null);
                }
            };

            update();
        }
    }

    public override void ResetToDefault()
    {
        _getPlayer().Data.instaTowers[_tower.towerId]?.Clear();
        
        TrackAnalytics("reset");
        ReloadVisuals?.Invoke();
    }

    public override string GetId()
    {
        return _tower.towerId;
    }
    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (var tiers in TierSet)
        {
            writer.WriteNumber(string.Join(",", tiers), _getPlayer().GetInstaTower(_tower.towerId, tiers).Quantity);
        }
        writer.WriteEndObject();
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            var key = reader.GetString()!;
            var tiers = key.Split(",").Select(int.Parse).ToArray();

            reader.Read();
            var quantity = reader.GetInt32();

            _getPlayer().GetInstaTower(_tower.towerId, tiers).Quantity = quantity;
        }
    }

    public override ModHelperImage GetIcon()
    {
        var image = base.GetIcon();
        var info = image.initialInfo;
        image.SetInfo(new Info(info.Name)
        {
            X = info.X, Y = info.Y,
            Size = 300
        });

        return image;
    }
}

public class PowerPlayerDataSetting : NumberPlayerDataSetting
{
    private readonly PowerModel _power;
    private readonly Func<Btd6Player> _getPlayer;

    public PowerPlayerDataSetting(PowerModel power, Func<Btd6Player> getPlayer) : base(LocalizationManager.Instance.Format(power.name),
        power.icon.GetGUID(), 0,
        () => getPlayer().GetPowerData(power.PowerId)?.Quantity ?? 0,
        t =>
        {
            if (getPlayer().IsPowerAvailable(power)) getPlayer().GetPowerData(power.PowerId).Quantity = t;
            else getPlayer().AddPower(power.PowerId, t);
        })
    {
        _power = power;
        _getPlayer = getPlayer;
    }
    
    protected override ModHelperComponent GetValue()
    {
        var panel = ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent),
            null, RectTransform.Axis.Horizontal, 100);
        panel.LayoutGroup.childAlignment = TextAnchor.MiddleRight;

        var data = _getPlayer().Data!;
        if (_power.IsPowerPro && data.powersProSaveData.dataByPower[_power.PowerId].unlockedTier.Value < 3)
        {
            panel.AddButton(new Info("UnlockUpgrades", 335, 160), VanillaSprites.GreenBtnLong,
                new Action(() =>
                {
                    data.powersProSaveData.dataByPower[_power.PowerId].unlockedTier.Value = 3;
                    
                    TrackAnalytics("unlock_upgrades");
                    ReloadVisuals?.Invoke();
                })).AddText(new Info("Text", 300, 100), "Unlock All Upgrades", 40);
        }
        else
        {
            panel.AddPanel(new Info("Spacing", 335));
        }
        
        var text = base.GetValue();
        text.SetInfo(new Info("ValueText", 320));
        panel.Add(text);

        return panel;
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("quantity", Getter());

        if (_power.IsPowerPro)
        {
            writer.WriteNumber("upgradeTier", _getPlayer().Data.powersProSaveData.dataByPower.TryGetValue(_power.PowerId, out var model) ? model.unlockedTier.ValueInt : 0);
        }
        
        writer.WriteEndObject();
    }
    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "quantity":
                {
                    reader.Read();
                    Setter(reader.GetInt32());
                    break;
                }
                case "upgradeTier":
                {
                    reader.Read();
                    var tier = reader.GetInt32();
                    if (tier <= 0)
                    {
                        _getPlayer().Data.powersProSaveData.dataByPower.Remove(_power.PowerId);
                        Setter(0);
                    }
                    else
                    {
                        Unlock();
                        _getPlayer().Data.powersProSaveData.dataByPower[_power.PowerId].unlockedTier.Value = tier;
                    }
                    break;
                }
            }
        }
    }

    public override string GetId()
    {
        return _power.name;
    }
}

public class SocialSeasonBadgePlayerDataSetting : PlayerDataSetting
{
    private readonly int _maxSeason;

    public SocialSeasonBadgePlayerDataSetting(int maxSeason) : base("Social Season Badges", VanillaSprites.EventSocialSeasonsIcon)
    {
        _maxSeason = maxSeason;
    }

    protected override ModHelperComponent GetValue()
    {
        return ModHelperPanel.Create(new Info("Value", InfoPreset.FillParent));
    }

    protected override void ShowEditValuePopup(PopupScreen screen)
    {
        var tierTypes = new[] { SocialSeasonBadgeType.None }
            .Concat(Enum.GetValues<SocialSeasonBadgeType>()
                .Where(t => t != SocialSeasonBadgeType.None && t != SocialSeasonBadgeType.SeasonChampion))
            .ToArray();

        var tierOptions = tierTypes
            .Select(t => t.ToString().Replace("Season", "").Replace("Tier", "Tier "))
            .ToIl2CppList();

        var seasonOptions = new[] { "All Seasons" }
            .Concat(Enumerable.Range(1, _maxSeason).Select(i => $"Season {i}"))
            .ToIl2CppList();

        var selectedSeason = 0;
        var selectedTier = 0;
        var champion = false;

        ModHelperDropdown? tierDropdown = null;
        ModHelperCheckbox? championCheckbox = null;

        int GetSeasonTierIndex(int season) =>
            Game.Player.Data.socialSeasonBadgesSequential.TryGetValue(season, out var badge) &&
            Enum.TryParse<SocialSeasonBadgeType>(badge, out var type)
                ? Math.Max(0, Array.IndexOf(tierTypes, type))
                : 0;

        void PopulateForSeason(int season)
        {
            selectedSeason = season;

            if (season == 0)
            {
                var allTiers = Enumerable.Range(1, _maxSeason).Select(GetSeasonTierIndex).Distinct().ToArray();
                selectedTier = allTiers.Length == 1 ? allTiers[0] : 0;
                champion = Enumerable.Range(1, _maxSeason).All(s => Game.Player.Data.championSocialSeasons.Contains(s));
            }
            else
            {
                selectedTier = GetSeasonTierIndex(season);
                champion = Game.Player.Data.championSocialSeasons.Contains(season);
            }

            tierDropdown!.Dropdown.value = selectedTier;
            championCheckbox!.SetChecked(champion);
        }

        var popup = screen.ShowPopup(PopupScreen.Placement.inGameCenter, "Edit Value",
            "Edit social season badges",
            new Action(() =>
            {
                var seasons = selectedSeason == 0 ? Enumerable.Range(1, _maxSeason) : new[] { selectedSeason };
                var tier = tierTypes[selectedTier];

                foreach (var season in seasons)
                {
                    if (tier == SocialSeasonBadgeType.None) Game.Player.Data.socialSeasonBadgesSequential.Remove(season);
                    else Game.Player.Data.socialSeasonBadgesSequential[season] = tier.ToString();

                    if (champion && !Game.Player.Data.championSocialSeasons.Contains(season))
                    {
                        Game.Player.Data.championSocialSeasons.Add(season);
                    }
                    else if (!champion)
                    {
                        Game.Player.Data.championSocialSeasons.Remove(season);
                    }
                }

                TrackAnalytics();
                ReloadVisuals?.Invoke();
            }), "Ok", new Action(() => { }), "Cancel",
            Popup.TransitionAnim.Scale, PopupScreen.BackGround.Grey).WaitForCompletion().FindObject("Layout");

        var table = popup.AddModHelperComponent(ModHelperTable.Create(
            new Info("SocialSeasonSettings", 1500, 400), 2,
            VanillaSprites.InsertPanelWhiteRound, 70, new[] { 1, 1 },
            60, 150, new RectOffset { top = 35, left = 50, right = 50 }));

        table.Background.color = new Color(0.29f, 0.51f, 0.81f);
        table.transform.MoveAfterSibling(popup.FindObject("Body").transform, true);

        tierDropdown = ModHelperDropdown.Create(new Info("TierDropdown", 600, 125),
            tierOptions, 1000, new Action<int>(i => selectedTier = i),
            VanillaSprites.BlueInsertPanelRound, 60f);

        championCheckbox = ModHelperCheckbox.Create(new Info("ChampionCheckbox", 100),
            false, VanillaSprites.SmallSquareDarkInner,
            new Action<bool>(b => champion = b));

        table.SetValue(0, 0, ModHelperText.Create(new Info("Text"), "Max Tier", 65));
        table.SetValue(0, 1, tierDropdown);
        table.SetValue(1, 0, ModHelperText.Create(new Info("Text"), "Champion", 65));
        table.SetValue(1, 1, championCheckbox);

        popup.AddModHelperPanel(new Info("Spacing", 90))
            .transform.MoveAfterSibling(table.transform, true);
        
        var seasonPanel = popup.AddModHelperPanel(new Info("SeasonPanel", 1500, 150),
            null, RectTransform.Axis.Horizontal, 50);
        seasonPanel.transform.MoveAfterSibling(table.transform, true);

        seasonPanel.AddText(new Info("SeasonText", 300, 125), "Season", 65);
        seasonPanel.AddModHelperComponent(ModHelperDropdown.Create(
            new Info("SeasonDropdown", 800, 125),
            seasonOptions, 1000, new Action<int>(PopulateForSeason),
            VanillaSprites.BlueInsertPanelRound, 60f));

        popup.AddModHelperPanel(new Info("Spacing", 90))
            .transform.MoveAfterSibling(seasonPanel.transform, true);
        PopulateForSeason(0);
    }

    public override void ResetToDefault()
    {
        Game.Player.Data.socialSeasonBadgesSequential.Clear();
        Game.Player.Data.championSocialSeasons.Clear();
        
        TrackAnalytics("reset");
        ReloadVisuals?.Invoke();
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();

        writer.WriteStartObject("sequential");
        foreach (var kv in Game.Player.Data.socialSeasonBadgesSequential)
        {
            writer.WriteString(kv.Key.ToString(), kv.Value);
        }
        writer.WriteEndObject();

        writer.WriteStartArray("champion");
        foreach (var season in Game.Player.Data.championSocialSeasons)
        {
            writer.WriteNumberValue(season);
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
    }

    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        Game.Player.Data.socialSeasonBadgesSequential.Clear();
        Game.Player.Data.championSocialSeasons.Clear();

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "sequential":
                    reader.Read();
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject) break;
                        var season = int.Parse(reader.GetString()!);
                        reader.Read();
                        Game.Player.Data.socialSeasonBadgesSequential[season] = reader.GetString()!;
                    }
                    break;
                case "champion":
                    reader.Read();
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray) break;
                        Game.Player.Data.championSocialSeasons.Add(reader.GetInt32());
                    }
                    break;
            }
        }
    }
}

public class PerkPlayerDataSetting : BoolPlayerDataSetting
{
    private readonly string _id;

    private static bool GetUnlocked(string id) => Game.Player.Data.profilePerkData.unlockedPerks.Contains(id);
    private static void SetUnlocked(string id, bool value)
    {
        if (value)
        {
            Game.Player.AddSocialSeasonPerk(id);
            Game.Player.Data.profilePerkData.unlockedPerks.Add(id);
        }
        else
        {
            Game.Player.DebugRemoveSocialSeasonPerk(id);
            Game.Player.Data.profilePerkData.unlockedPerks.Remove(id);
        }
    }

    private static bool GetActive(string id) => Game.Player.Data.profilePerkData.activePerks.Contains(id);
    private static void SetActive(string id, bool value)
    {
        Game.Player.SetPerkActive(id, value);
        if (value) Game.Player.Data.profilePerkData.activePerks.Add(id);
        else Game.Player.Data.profilePerkData.activePerks.Remove(id);
    }
    
    public PerkPlayerDataSetting(string id, SeasonPerkModel perk) : base(perk.title, perk.icon.AssetGUID, false,
        () =>
        {
            // backwards compat...
            Game.Player.Data.profilePerkData.unlockedPerks.Remove(perk.title);
            Game.Player.SetPerkActive(perk.title, false);
            Game.Player.DebugRemoveSocialSeasonPerk(perk.title);
            Game.Player.Data.profilePerkData.activePerks.Remove(perk.title);

            return GetUnlocked(id);
        }, t => { SetUnlocked(id, t); SetActive(id, t); })
    {
        _id = id;
    }

    protected override void SerializeSelf(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();

        writer.WriteBoolean("unlocked", GetUnlocked(_id));
        writer.WriteBoolean("active", GetActive(_id));

        writer.WriteEndObject();
    }

    protected override void DeserializeSelf(ref Utf8JsonReader reader)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return;

            switch (reader.GetString())
            {
                case "unlocked":
                    reader.Read();
                    SetUnlocked(_id, reader.GetBoolean());
                    break;
                case "active":
                    reader.Read();
                    SetActive(_id, reader.GetBoolean());
                    break;
            }
        }
    }
}