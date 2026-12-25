using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Elements;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.Models;
using ExileCore2.Shared.Enums;
using NinjaPricer.API.PoeNinja;
using NinjaPricer.API.PoeNinja.Models;
using NinjaPricer.Enums;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using RectangleF = ExileCore2.Shared.RectangleF;

namespace NinjaPricer;

public partial class NinjaPricer
{
    private CustomItem _inspectedItem;
    private Element _tooltipShownWhileAltHeld;

    private static readonly Dictionary<string, string> ShardMapping = new()
    {
        { "Transmutation Shard", "Orb of Transmutation" },
        { "Alteration Shard", "Orb of Alteration" },
        { "Annulment Shard", "Orb of Annulment" },
        { "Exalted Shard", "Exalted Orb" },
        { "Mirror Shard", "Mirror of Kalandra" },
        { "Regal Shard", "Regal Orb" },
        { "Alchemy Shard", "Orb of Alchemy" },
        { "Chaos Shard", "Chaos Orb" },
        { "Ancient Shard", "Ancient Orb" },
        { "Engineer's Shard", "Engineer's Orb" },
        { "Harbinger's Shard", "Harbinger's Orb" },
        { "Horizon Shard", "Orb of Horizons" },
        { "Binding Shard", "Orb of Binding" },
        { "Scroll Fragment", "Scroll of Wisdom" },
        { "Ritual Splinter", "Ritual Vessel" },
        { "Crescent Splinter", "The Maven's Writ" },
        { "Timeless Vaal Splinter", "Timeless Vaal Emblem" },
        { "Timeless Templar Splinter", "Timeless Templar Emblem" },
        { "Timeless Eternal Empire Splinter", "Timeless Eternal Emblem" },
        { "Timeless Maraketh Splinter", "Timeless Maraketh Emblem" },
        { "Timeless Karui Splinter", "Timeless Karui Emblem" },
        { "Splinter of Xoph", "Xoph's Breachstone" },
        { "Splinter of Tul", "Tul's Breachstone" },
        { "Splinter of Esh", "Esh's Breachstone" },
        { "Splinter of Uul-Netol", "Uul-Netol's Breachstone" },
        { "Splinter of Chayula", "Chayula's Breachstone" },
        //{ "Simulacrum Splinter", "Simulacrum" },
        { "Chance Shard", "Orb of Chance" },
    };

    private double DivinePrice => CollectedData?.DivineToExaltedRate ?? 0;
    private double ChaosPrice => CollectedData?.ChaosToExaltedRate ?? 0;

    private List<NormalInventoryItem> GetInventoryItems()
    {
        var inventory = GameController.Game.IngameState.IngameUi.InventoryPanel;
        return !inventory.IsVisible ? null : inventory[InventoryIndex.PlayerInventory].VisibleInventoryItems.ToList();
    }

    private static List<CustomItem> FormatItems(IEnumerable<NormalInventoryItem> itemList)
    {
        return itemList?.Where(x => x?.Item?.IsValid == true).Select(inventoryItem => new CustomItem(inventoryItem)).ToList() ?? [];
    }

    private static bool TryGetShardParent(string shardBaseName, out string shardParent)
    {
        return ShardMapping.TryGetValue(shardBaseName ?? "<unknown>", out shardParent);
    }

    private void GetHoveredItem()
    {
        try
        {
            var uiHover = GameController.Game.IngameState.UIHover;
            HoveredItemTooltipRect = GetHoveredTooltipRect(uiHover);
            if (uiHover.Address != 0 && uiHover.AsObject<HoverItemIcon>().ToolTipType != ToolTipType.ItemInChat)
            {
                var inventoryItemIcon = uiHover.AsObject<NormalInventoryItem>();
                var tooltip = inventoryItemIcon.Tooltip;
                var poeEntity = inventoryItemIcon.Item;
                if (tooltip != null && poeEntity.Address != 0 && poeEntity.IsValid)
                {
                    var item = inventoryItemIcon.Item;
                    var baseItemType = GameController.Files.BaseItemTypes.Translate(item.Path);
                    if (baseItemType != null)
                    {
                        HoveredItem = new CustomItem(inventoryItemIcon);
                        if (Settings.DebugSettings.InspectHoverHotkey.PressedOnce())
                        {
                            _inspectedItem = HoveredItem;
                        }
                        if (HoveredItem.ItemType != ItemTypes.None)
                            GetValue(HoveredItem);
                    }
                }
            }

            HoveredItemTooltipRect ??= HoveredItem?.Element?.Tooltip?.GetClientRectCache;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"Failed to get the hovered item: {ex}");
        }
    }

    private RectangleF? GetHoveredTooltipRect(Element uiHover)
    {
        // The advanced tooltip can stay on the original item while the cursor moves.
        var altHeld = Input.IsKeyDown(Keys.Menu);
        var tooltip = altHeld && _tooltipShownWhileAltHeld is { Address: not 0, IsVisible: true } heldTooltip
            ? heldTooltip
            : FindShownTooltip(uiHover);
        _tooltipShownWhileAltHeld = altHeld ? tooltip : null;

        if (tooltip == null)
            return null;

        var rect = tooltip.GetClientRect();
        return rect.Width > 0 && rect.Height > 0 ? rect : null;
    }

    private Element FindShownTooltip(Element uiHover)
    {
        var hovered = uiHover is { Address: not 0, IsValid: true }
            ? uiHover
            : GameController.IngameState.UIHoverElement;
        var tooltip = hovered is { Address: not 0, IsValid: true } ? hovered.Tooltip : null;
        return tooltip is { Address: not 0, IsVisible: true } ? tooltip : null;
    }

    private void GetValue(IEnumerable<CustomItem> items, bool allowLeagueFallback = false)
    {
        if (items == null)
        {
            return;
        }

        foreach (var customItem in items)
        {
            GetValue(customItem, allowLeagueFallback);
        }
    }

    private T GetValue<T>(T items) where T : IReadOnlyCollection<CustomItem>
    {
        if (items == null)
        {
            return default;
        }

        foreach (var customItem in items)
        {
            GetValue(customItem);
        }

        return items;
    }

    private static StashOverview GetMatchingUniqueData(CollectiveApiData root, ItemTypes type)
    {
        return type switch
        {
            ItemTypes.UniqueAccessory => root.Accessories,
            ItemTypes.UniqueArmour => root.Armour,
            ItemTypes.UniqueFlask => root.Flasks,
            ItemTypes.UniqueJewel => root.Jewels,
            ItemTypes.UniqueWeapon => root.Weapons,
            ItemTypes.UniqueCharm => root.Charms,
            ItemTypes.Relic => root.SanctumRelics,
            ItemTypes.UniqueTablet => root.UniqueTablets,
            _ => null,
        };
    }

    private static ExchangeOverview GetMatchingExchangeData(CollectiveApiData root, ItemTypes type)
    {
        return type switch
        {
            ItemTypes.None => null,
            ItemTypes.Currency => root.Currency,
            ItemTypes.Essence => root.Essences,
            ItemTypes.Fragment => root.Fragments,
            ItemTypes.SkillGem => root.LineageSupportGems,
            ItemTypes.UncutGem => root.UncutGems,
            ItemTypes.Omen => root.Ritual,
            ItemTypes.Catalyst => root.Breach,
            ItemTypes.Delirium => root.Delirium,
            ItemTypes.Rune => root.Runes,
            ItemTypes.Ultimatum => root.SoulCores,
            ItemTypes.Idol => root.Idols,
            ItemTypes.Expedition => root.Expedition,
            ItemTypes.Abyss => root.Abyss,
            ItemTypes.Verisium => root.Verisium,
            _ => null,
        };
    }

    private (double? ExaltedValue, bool IsLeague) GetRunestoneRewardQuote(BaseItemType reward)
    {
        SyncCurrentLeague();
        return reward == null ? default : GetRunestoneRewardQuote(new CustomItem(reward));
    }

    private (double? ExaltedValue, bool IsLeague) GetRunestoneRewardQuote(CustomItem item)
    {
        GetValue(item, allowLeagueFallback: true, normalizeForRunestone: true);
        var price = item.PriceData;
        return IsPositivePrice(price.MinChaosValue)
            ? ((double?)price.MinChaosValue, price.FallbackLeagueTag != null)
            : default;
    }

    private static bool IsPositivePrice(double value) => double.IsFinite(value) && value > 0;

    private void GetValue(CustomItem item, bool allowLeagueFallback = false, bool normalizeForRunestone = false)
    {
        try
        {
            item.PriceData = new RelevantPriceData();
            if (Settings.ValuationDisablingSettings.IsValuationDisabled(item.ItemType))
                return;

            var (prices, fallbackPrices) = _downloader.GetPrices();
            if (prices != null)
            {
                ApplyPrice(item, prices);
                if (item.Rarity == ItemRarity.Unique && IsPositivePrice(item.PriceData.MinChaosValue))
                    item.PriceData.RollReference = _uniqueDrops.Lookup(item, prices.League);
            }

            if (!allowLeagueFallback || fallbackPrices == null || item.PriceData.HasUniqueQuote ||
                IsPositivePrice(item.PriceData.MinChaosValue))
                return;

            ApplyPrice(item, fallbackPrices);
            if (!IsPositivePrice(item.PriceData.MinChaosValue) && !item.PriceData.HasUniqueQuote)
                return;

            if (normalizeForRunestone && prices != null)
            {
                // Both quotes enter the planner in Standard ex. Convert through the source
                // league's Divine rate before applying the Standard rate.
                if (!IsPositivePrice(prices.DivineToExaltedRate) || !IsPositivePrice(fallbackPrices.DivineToExaltedRate))
                {
                    item.PriceData.MinChaosValue = 0;
                    return;
                }

                item.PriceData.MinChaosValue = item.PriceData.MinChaosValue /
                    fallbackPrices.DivineToExaltedRate * prices.DivineToExaltedRate;
            }

            item.PriceData.FallbackChaosRate = fallbackPrices.ChaosToExaltedRate;
            item.PriceData.FallbackLeagueTag = fallbackPrices.LeagueTag;
        }
        catch (Exception)
        {
            if (Settings.DebugSettings.EnableDebugLogging) { LogMessage($"{GetCurrentMethod()}.GetValue()", 5, Color.Red); }
        }
        finally
        {
            item.PriceData.MinChaosValue = Math.Max(0, item.PriceData.MinChaosValue);
            item.PriceData.MaxChaosValue = Math.Max(item.PriceData.MaxChaosValue, item.PriceData.MinChaosValue);
        }
    }

    private static void ApplyPrice(CustomItem item, CollectiveApiData prices)
    {
        switch (item.ItemType) // easier to get data for each item type and handle logic based on that
        {
            case ItemTypes.Currency:
            {
                if (item.BaseName == "Exalted Orb")
                {
                    item.PriceData.MinChaosValue = item.CurrencyInfo.StackSize;
                    break;
                }

                var (pricedStack, pricedItem) = item.CurrencyInfo.IsShard && TryGetShardParent(item.BaseName, out var shardParent)
                    ? (item.CurrencyInfo.MaxStackSize > 0 ? item.CurrencyInfo.MaxStackSize : 20, shardParent)
                    : (1, item.BaseName);
                var data = prices.Currency;
                if (data == null || !data.LinesByName.TryGetValue(pricedItem, out var currencySearch))
                {
                    data = prices.Forgemarks;
                    if (data == null || !data.LinesByName.TryGetValue(pricedItem, out currencySearch))
                        break;
                }

                var rate = data == prices.Forgemarks && data.Core?.Primary == "divine" && IsPositivePrice(prices.DivineToExaltedRate)
                    ? prices.DivineToExaltedRate : data.PrimaryToExaltedRate;
                item.PriceData.MinChaosValue = item.CurrencyInfo.StackSize * currencySearch.Line.PrimaryValue * rate / pricedStack;
                item.PriceData.ChangeInLast7Days = currencySearch.Line.Sparkline?.TotalChange ?? 0;
                item.PriceData.DetailsId = currencySearch.Item.DetailsId;
                break;
            }
            case ItemTypes.Fragment:
            {
                var (pricedStack, pricedItem) = item.CurrencyInfo.IsShard && TryGetShardParent(item.BaseName, out var shardParent)
                    ? (item.CurrencyInfo.MaxStackSize > 0 ? item.CurrencyInfo.MaxStackSize : 20, shardParent)
                    : (1, item.BaseName);
                if (prices.Fragments is { } data && data.LinesByName.TryGetValue(pricedItem, out var fragmentSearch))
                {
                    item.PriceData.MinChaosValue = item.CurrencyInfo.StackSize * fragmentSearch.Line.PrimaryValue * data.PrimaryToExaltedRate / pricedStack;
                    item.PriceData.ChangeInLast7Days = fragmentSearch.Line.Sparkline?.TotalChange ?? 0;
                    item.PriceData.DetailsId = fragmentSearch.Item.DetailsId;
                }

                break;
            }
            case ItemTypes.Tablet:
            {
                var match = prices.Tablets?.Lines?.FirstOrDefault(x => x.BaseType == item.BaseName && x.Variant == item.Rarity.ToString());
                if (match != null)
                {
                    item.PriceData.MinChaosValue = match.PrimaryValue * prices.Tablets.PrimaryToExaltedRate;
                    item.PriceData.ChangeInLast7Days = match.Sparkline?.TotalChange ?? 0;
                    item.PriceData.DetailsId = match.DetailsId;
                }

                break;
            }
            case var v when GetMatchingExchangeData(prices, v) is { } exchangeData:
                var genericCurrencySearch = exchangeData.LinesByName.GetValueOrDefault(item.BaseName);
                if (genericCurrencySearch != default)
                {
                    item.PriceData.MinChaosValue = item.CurrencyInfo.StackSize * genericCurrencySearch.Line.PrimaryValue * exchangeData.PrimaryToExaltedRate;
                    item.PriceData.ChangeInLast7Days = genericCurrencySearch.Line.Sparkline?.TotalChange ?? 0;
                    item.PriceData.DetailsId = genericCurrencySearch.Item.DetailsId;
                }

                break;
            case var v when GetMatchingUniqueData(prices, v) is { Lines: not null } stashData:
            {
                var matches = UniqueCatalog.For(stashData)
                    .Quotes(item.BaseName, item.UniqueName, item.UniqueNameCandidates);
                // Category snapshots can be hours apart. Use the same currency snapshot for
                // both legs of a Divine -> Exalted -> Chaos conversion.
                if (matches.Count == 0) break;
                var rate = stashData.Core?.Primary switch
                {
                    "divine" when IsPositivePrice(prices.DivineToExaltedRate) => prices.DivineToExaltedRate,
                    "exalted" => 1,
                    _ => stashData.Core?.Rates?.Exalted ?? 0
                };
                if (!IsPositivePrice(rate))
                {
                    if (matches.Any(x => x.PrimaryValue > 0)) break;
                    rate = 1; // Zero in any currency is still zero.
                }

                if (matches.Count == 1)
                {
                    item.PriceData.MinChaosValue = matches[0].PrimaryValue * rate;
                    item.PriceData.ChangeInLast7Days = matches[0].Sparkline?.TotalChange ?? 0;
                    item.PriceData.DetailsId = matches[0].DetailsId;
                }
                else
                {
                    item.PriceData.MinChaosValue = matches.Min(x => x.PrimaryValue) * rate;
                    item.PriceData.MaxChaosValue = matches.Max(x => x.PrimaryValue) * rate;
                    item.PriceData.ChangeInLast7Days = 0;
                    item.PriceData.DetailsId = matches[0].DetailsId;
                }
                item.PriceData.HasUniqueQuote = double.IsFinite(item.PriceData.MinChaosValue) &&
                                                double.IsFinite(item.PriceData.MaxChaosValue);
                break;
            }
        }
    }

    private bool ShouldUpdateValues()
    {
        if (StashUpdateTimer.ElapsedMilliseconds > Settings.DataSourceSettings.ItemUpdatePeriodMs)
        {
            StashUpdateTimer.Restart();
            if (Settings.DebugSettings.EnableDebugLogging) { LogMessage($"{GetCurrentMethod()} ValueUpdateTimer.Restart()", 5, Color.DarkGray); }
        }
        else
        {
            return false;
        }
        // TODO: Get inventory items and not just stash tab items, this will be done at a later date
        try
        {
            if (!Settings.StashValueSettings.Show)
            {
                if (Settings.DebugSettings.EnableDebugLogging) { LogMessage($"{GetCurrentMethod()}.ShouldUpdateValues() Stash is not visible", 5, Color.DarkGray); }
                return false;
            }
        }
        catch (Exception)
        {
            if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.ShouldUpdateValues()", 5, Color.DarkGray);
            return false;
        }

        if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.ShouldUpdateValues() == True", 5, Color.LimeGreen);
        return true;
    }

    private bool ShouldUpdateValuesInventory()
    {
        if (InventoryUpdateTimer.ElapsedMilliseconds > Settings.DataSourceSettings.ItemUpdatePeriodMs)
        {
            InventoryUpdateTimer.Restart();
            if (Settings.DebugSettings.EnableDebugLogging) { LogMessage($"{GetCurrentMethod()} ValueUpdateTimer.Restart()", 5, Color.DarkGray); }
        }
        else
        {
            return false;
        }
        // TODO: Get inventory items and not just stash tab items, this will be done at a later date
        try
        {
            if (!Settings.InventoryValueSettings.Show.Value || !GameController.Game.IngameState.IngameUi.InventoryPanel.IsVisible)
            {
                if (Settings.DebugSettings.EnableDebugLogging) { LogMessage($"{GetCurrentMethod()}.ShouldUpdateValuesInventory() Inventory is not visible", 5, Color.DarkGray); }
                return false;
            }

            // Dont continue if the stash page isnt even open
            if (GameController.Game.IngameState.IngameUi.InventoryPanel[InventoryIndex.PlayerInventory].VisibleInventoryItems == null)
            {
                if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.ShouldUpdateValuesInventory() Items == null", 5, Color.DarkGray);
                return false;
            }
        }
        catch (Exception)
        {
            if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.ShouldUpdateValuesInventory()", 5, Color.DarkGray);
            return false;
        }

        if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.ShouldUpdateValuesInventory() == True", 5, Color.LimeGreen);
        return true;
    }
}
