using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.Models;
using ExileCore2.Shared.Enums;
using NinjaPricer.Enums;

namespace NinjaPricer;

public class CustomItem
{
    public static NinjaPricer Core;
    public string BaseName;
    public string UniqueName;
    internal readonly long RetryArtAt;
    public readonly string ClassName;
    public readonly bool IsIdentified;
    public readonly bool IsCorrupted;
    public readonly bool IsWeapon;
    public readonly bool IsHovered;
    public Element Element;
    public readonly Entity Entity;
    public int ItemLevel;
    public readonly string Path;
    public readonly int Quality;
    public readonly int GemLevel;
    public string GemName;
    public readonly ItemRarity Rarity;
    public readonly int Sockets;
    public readonly List<string> UniqueNameCandidates = [];
    public ItemTypes ItemType;
    public readonly List<string> EnchantedStats;
    public readonly string CapturedMonsterName;

    public readonly uint EntityId;
    public MapData MapInfo { get; set; } =  new MapData();
    public CurrencyData CurrencyInfo { get; set; } =  new CurrencyData();
    public NinjaPricer.RelevantPriceData PriceData { get; set; } = new NinjaPricer.RelevantPriceData();

    public static void InitCustomItem(NinjaPricer core)
    {
        Core = core;
    }

    public class MapData
    {
        public bool IsMap;
        public int MapTier;
    }
    public class CurrencyData
    {
        public bool IsShard;
        public int StackSize = 1;
        public int MaxStackSize = 0;
    }

    public CustomItem()
    {
    }

    public CustomItem(NormalInventoryItem item) : this(item.Item, item)
    {
    }

    public CustomItem(BaseItemType baseItemType)
    {
        Path = baseItemType.Metadata;
        ClassName = baseItemType.ClassName ?? string.Empty;
        BaseName = baseItemType.BaseName ?? string.Empty;
        ComputeType(null);
    }

    public CustomItem(Entity itemEntity, Element element)
    {
        try
        {
            EntityId = itemEntity.Id;
            if (element != null && element.Address != 0)
                Element = element;

            Path = itemEntity.Path;
            Entity = itemEntity;
            var baseItemType = Core.GameController.Files.BaseItemTypes.Translate(itemEntity.Path);
            ClassName = baseItemType?.ClassName ?? string.Empty;
            BaseName = baseItemType?.BaseName ?? string.Empty;
            var weaponClasses = new List<string>
            {
                "One Hand Mace",
                "Two Hand Mace",
                "One Hand Axe",
                "Two Hand Axe",
                "One Hand Sword",
                "Two Hand Sword",
                "Spear",
                "Flail",
                "Bow",
                "Crossbow",
                "Claw",
                "Dagger",
                "Sceptre",
                "Staff",
                "Talisman",
                "Warstaff",
                "Quarterstaff",
                "Quarterstaves",
                "Wand",
            };
            if (itemEntity.TryGetComponent<Quality>(out var quality))
            {
                Quality = quality.ItemQuality;
            }

            if (itemEntity.TryGetComponent<SkillGem>(out var skillGem))
            {
                GemLevel = skillGem.Level;
                GemName = skillGem.GemEffect?.Name;
            }

            if (itemEntity.TryGetComponent<Base>(out var @base))
            {
                IsCorrupted = @base.isCorrupted;
                ItemLevel = @base.CurrencyItemLevel;
            }

            if (itemEntity.TryGetComponent<Mods>(out var mods))
            {
                Rarity = mods.ItemRarity;
                IsIdentified = mods.Identified;
                ItemLevel = mods.ItemLevel;
                EnchantedStats = mods.EnchantedStats;
                if (IsIdentified && Rarity == ItemRarity.Unique)
                    UniqueName = UniqueCatalog.Name(mods.UniqueName);
            }

            if (itemEntity.TryGetComponent<Sockets>(out var sockets))
            {
                try
                {
                    Sockets = sockets.NumberOfSockets;
                }
                catch
                {
                }
            }

            if (weaponClasses.Any(ClassName.Equals))
                IsWeapon = true;

            MapInfo.MapTier = itemEntity.TryGetComponent<Map>(out var map) ? map.Tier : 0;
            MapInfo.IsMap = MapInfo.MapTier > 0;

            if (itemEntity.TryGetComponent<Stack>(out var stack))
            {
                CurrencyInfo.StackSize = stack.Size;
                CurrencyInfo.MaxStackSize = stack.Info.MaxStackSize;
                if (BaseName.EndsWith(" Shard") || 
                    BaseName.EndsWith(" Fragment") ||
                    BaseName.EndsWith(" Splinter") ||
                    BaseName.StartsWith("Splinter of"))
                    CurrencyInfo.IsShard = true;
            }

            if (itemEntity.TryGetComponent<CapturedMonster>(out var capturedMonster))
            {
                CapturedMonsterName = capturedMonster.MonsterVariety?.MonsterName;
            }

            IsHovered = Core.GameController.Game.IngameState.UIHover.AsObject<NormalInventoryItem>().Address == Element?.Address;

            ComputeType(itemEntity);
            if (!IsIdentified && Rarity == ItemRarity.Unique)
            {
                var artPath = itemEntity.GetComponent<RenderItem>()?.ResourcePath;
                UniqueNameCandidates = Core.ResolveUniqueArt(artPath, BaseName, ItemType);
                if (UniqueNameCandidates.Count == 0)
                    RetryArtAt = Environment.TickCount64 + (string.IsNullOrEmpty(artPath) ? 300 : 3000);
            }
        }
        catch (Exception exception)
        {
            if (Core.Settings.DebugSettings.EnableDebugLogging)
                Core.LogError($"Ninja Pricer.CustomItem Error:\n{exception}");
        }

    }

    private void ComputeType(Entity itemEntity)
    {
        // sort items into types to use correct json data later from poe.ninja
        // This might need tweaking since if this catches anything other than currency.
        // Some components are still loading when a ground label first appears.
        if (Rarity == ItemRarity.Unique)
        {
            ItemType = UniqueType(ClassName);
            if (ItemType != ItemTypes.None) return;
        }

        if (Path?.StartsWith("Metadata/Items/SoulCores/RuneOfTheAncients", StringComparison.Ordinal) == true)
        {
            ItemType = ItemTypes.Rune;
        }
        else if (ClassName == "StackableCurrency" &&
                 Path?.StartsWith("Metadata/Items/Currency/ConquerorsReforge", StringComparison.Ordinal) == true)
        {
            // Includes Sanguar Oil, which the generic currency filter excludes.
            ItemType = Path.EndsWith("Quest", StringComparison.Ordinal) ? ItemTypes.None : ItemTypes.Currency;
        }
        else if (ClassName == "StackableCurrency" && (
                     BaseName.EndsWith(" Alloy") ||
                     Path.StartsWith("Metadata/Items/Currency/CurrencyVerisium", StringComparison.Ordinal)))
        {
            ItemType = ItemTypes.Verisium;
        }
        else if (ClassName == "TowerAugmentation")
        {
            ItemType = Rarity == ItemRarity.Unique ? ItemTypes.UniqueTablet : ItemTypes.Tablet;
        }
        else if (ClassName == "StackableCurrency" &&
                 (Path.StartsWith("Metadata/Items/Currency/Distilled", StringComparison.Ordinal) ||
                  Path.StartsWith("Metadata/Items/Currency/EndgameDistilled")))
        {
            ItemType = ItemTypes.Delirium;
        }
        else if (ClassName == "StackableCurrency" && Path.Contains("Metadata/Items/Currency/Abyssal", StringComparison.Ordinal) || 
                 ClassName == "SoulCore" && Path.EndsWith("Gaze"))
        {
            ItemType = ItemTypes.Abyss;
        }
        else if (ClassName == "StackableCurrency" && (
                     BaseName.EndsWith("Artifact") ||
                     BaseName.Contains("Coinage") ||
                     Path.StartsWith("Metadata/Items/Currency/CurrencySetKalguuranSkillGemLevel", StringComparison.Ordinal) ||
                     Path.StartsWith("Metadata/Items/Currency/CurrencyArcaneFlux", StringComparison.Ordinal) ||
                     Path.StartsWith("Metadata/Items/Currency/Expedition/ExpeditionPinnacleKey", StringComparison.Ordinal)) ||
                 ClassName == "SoulCore" && (
                     Path.StartsWith("Metadata/Items/SoulCores/Carved", StringComparison.Ordinal) ||
                     Path.StartsWith("Metadata/Items/SoulCores/Emergent", StringComparison.Ordinal)) ||
                 ClassName == "Expedition2Logbooks")
        {
            ItemType = ItemTypes.Expedition;
        }
        else if (ClassName == "StackableCurrency" &&
            !BaseName.StartsWith("Crescent Splinter") &&
            !BaseName.StartsWith("Simulacrum") &&
            !BaseName.EndsWith("Delirium Orb") &&
            !BaseName.Contains("Essence") &&
            !BaseName.Contains("Rune") &&
            !BaseName.EndsWith(" Oil") &&
            !BaseName.Contains("Tattoo ") &&
            !BaseName.StartsWith("Omen ") &&
            !BaseName.EndsWith("Artifact") &&
            !BaseName.Contains("Astragali") &&
            !BaseName.Contains("Burial Medallion") &&
            !BaseName.Contains("Scrap Metal") &&
            !BaseName.Contains("Exotic Coinage") &&
            !BaseName.Contains("Remnant of") &&
            !BaseName.Contains("Timeless ") &&
            BaseName != "Prophecy" &&
            BaseName != "Charged Compass" &&
            ClassName != "MapFragment" &&
            !BaseName.EndsWith(" Fossil") &&
            !BaseName.EndsWith(" Alloy") &&
            !BaseName.StartsWith("Splinter of ") &&
            ClassName != "Incubator" &&
            !BaseName.EndsWith(" Catalyst") &&
            BaseName != "Valdo's Puzzle Box" &&
            BaseName != "Breach Splinter" ||
            BaseName == "Vaal Siphoner")
        {
            ItemType = ItemTypes.Currency;
        }
        else if (BaseName.EndsWith(" Catalyst") || BaseName == "Breach Splinter" || BaseName == "Breachstone")
        {
            ItemType = ItemTypes.Catalyst;
        }
        else if (ClassName == "Omen" || Path == "Metadata/Items/SoulCores/AugmentAnoint")
        {
            // Expedition Sagas are Omens. Their quotes are in the Ritual feed, alongside other Omens.
            ItemType = ItemTypes.Omen;
        }
        else if (Path.Contains("Metadata/Items/DivinationCards"))
        {
            ItemType = ItemTypes.DivinationCard;
        }
        else if (BaseName.Contains("Essence") || BaseName.Contains("Remnant of"))
        {
            ItemType = ItemTypes.Essence;
        }
        else if (ClassName == "SoulCore" && (BaseName.Contains("Rune") || Path.StartsWith("Metadata/Items/SoulCores/Rune", StringComparison.Ordinal)))
        {
            ItemType = ItemTypes.Rune;
        }
        else if (ClassName == "SoulCore" && (BaseName.Contains("Soul Core") || Path.StartsWith("Metadata/Items/SoulCores/Thesis", StringComparison.Ordinal)))
        {
            ItemType = ItemTypes.Ultimatum;
        }
        else if (ClassName == "SoulCore" && BaseName.Contains("Idol"))
        {
            ItemType = ItemTypes.Idol;
        }
        else if (ClassName == "SoulCore" && BaseName.Contains("Talisman"))
        {
            ItemType = ItemTypes.Talisman;
        }
        else if (ClassName == "Relic")
        {
            ItemType = ItemTypes.Relic;
        }
        else if (ClassName == "MapFragment" ||
                 BaseName.Contains("Timeless ") ||
                 BaseName.StartsWith("Simulacrum") ||
                 ClassName == "StackableCurrency" && BaseName.EndsWith("Splinter") ||
                 BaseName.StartsWith("Crescent Splinter") ||
                 ClassName == "VaultKey" ||
                 BaseName == "Valdo's Puzzle Box" ||
                 ClassName == "VaultKey" ||
                 ClassName == "PinnacleKeyStackable")
        {
            ItemType = ItemTypes.Fragment;
        }
        else if (ClassName is "Support Skill Gem" or "Active Skill Gem")
        {
            ItemType = ItemTypes.SkillGem;
        }
        else if (ClassName is "UncutReservationGemStackable" or "UncutSkillGemStackable" or "UncutSupportGemStackable")
        {
            ItemType = ItemTypes.UncutGem;
        }
        else if (Rarity == ItemRarity.Unique)
        {
            if (itemEntity?.HasComponent<Armour>() == true) ItemType = ItemTypes.UniqueArmour;
            else if (itemEntity?.HasComponent<Flask>() == true) ItemType = ItemTypes.UniqueFlask;
            else if (IsWeapon || itemEntity?.HasComponent<Weapon>() == true) ItemType = ItemTypes.UniqueWeapon;
        }
    }

    internal static ItemTypes UniqueType(string className) => className switch
    {
        "Amulet" or "Ring" or "Belt" => ItemTypes.UniqueAccessory,
        "UtilityFlask" => ItemTypes.UniqueCharm,
        "LifeFlask" or "ManaFlask" => ItemTypes.UniqueFlask,
        "TowerAugmentation" => ItemTypes.UniqueTablet,
        "Jewel" => ItemTypes.UniqueJewel,
        "Relic" => ItemTypes.Relic,
        "Body Armour" or "Helmet" or "Boots" or "Gloves" or "Focus" or "Buckler" or "TowerShield"
            or "CrestShield" or "Targe" or "Quiver" => ItemTypes.UniqueArmour,
        "One Hand Mace" or "Two Hand Mace" or "One Hand Sword" or "Two Hand Sword" or "Spear"
            or "Bow" or "Crossbow" or "Dagger" or "Sceptre" or "Staff" or "Warstaff" or "Quarterstaff"
            or "Talisman" or "Wand" => ItemTypes.UniqueWeapon,
        _ => ItemTypes.None
    };

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(UniqueName) ? BaseName : UniqueName;
    }
}
