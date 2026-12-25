using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.Shared.Cache;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Helpers;
using NinjaPricer.API.PoeNinja;
using NinjaPricer.Enums;
using static NinjaPricer.Enums.HaggleTypes.HaggleType;
using RectangleF = ExileCore2.Shared.RectangleF;

namespace NinjaPricer;

public partial class NinjaPricer
{
    public readonly Stopwatch StashUpdateTimer = Stopwatch.StartNew();
    public readonly Stopwatch InventoryUpdateTimer = Stopwatch.StartNew();
    public double StashTabValue { get; set; }
    public double InventoryTabValue { get; set; }
    public List<NormalInventoryItem> ItemList { get; set; } = new List<NormalInventoryItem>();
    public List<CustomItem> FormattedItemList { get; set; } = new List<CustomItem>();

    public List<NormalInventoryItem> InventoryItemList { get; set; } = new List<NormalInventoryItem>();
    public List<CustomItem> FormattedInventoryItemList { get; set; } = new List<CustomItem>();

    public List<CustomItem> ItemsToDrawList { get; set; } = new List<CustomItem>();
    public List<CustomItem> InventoryItemsToDrawList { get; set; } = new List<CustomItem>();
    public StashElement StashPanel { get; set; }
    public InventoryElement InventoryPanel { get; set; }
    public Element HagglePanel { get; set; }

    private CustomItem HoveredItem;
    private RectangleF? HoveredItemTooltipRect;

    private readonly CachedValue<List<ItemOnGround>> _slowGroundItems;
    private readonly CachedValue<List<ItemOnGround>> _groundItems;
    private CollectiveApiData _groundPrices;
    private CollectiveApiData _groundChallengePrices;
    private readonly Dictionary<uint, bool> _soundPlayedTracker = new Dictionary<uint, bool>();
    private readonly NamedDropTracker _namedSoundPlayedTracker = new();

    public NinjaPricer()
    {
        _slowGroundItems = new TimeCache<List<ItemOnGround>>(GetItemsOnGroundSlow, 500);
        _groundItems = new FrameCache<List<ItemOnGround>>(CacheUtils.RememberLastValue(GetItemsOnGround, new List<ItemOnGround>()));
    }

    private List<ItemOnGround> GetItemsOnGround(List<ItemOnGround> previousValue)
    {
        var (prices, fallbackPrices) = _downloader.GetPrices();
        var pricesChanged = _groundPrices != prices || _groundChallengePrices != fallbackPrices;
        _groundPrices = prices;
        _groundChallengePrices = fallbackPrices;

        var prevDict = previousValue
            .Where(x => x.Type == GroundItemProcessingType.WorldItem)
            .DistinctBy(x => (x.Item.Element?.Address, x.Item.Entity?.Address))
            .ToDictionary(x => (x.Item.Element?.Address, x.Item.Entity?.Address));
        var labelsOnGround = GameController.IngameState.IngameUi.ItemsOnGroundLabelElement.VisibleGroundItemLabels;
        var result = new List<ItemOnGround>();
        foreach (var description in labelsOnGround)
        {
            if (description.Entity.TryGetComponent<WorldItem>(out var worldItem) &&
                worldItem.ItemEntity is { IsValid: true } groundItemEntity)
            {
                var customItem = prevDict.GetValueOrDefault((description.Label?.Address, groundItemEntity.Address))?.Item;
                // Do not permanently cache a missing RenderItem from the first frame.
                if (customItem is { RetryArtAt: > 0 } && (pricesChanged || Environment.TickCount64 >= customItem.RetryArtAt))
                    customItem = null;
                var isNewItem = customItem == null;
                customItem ??= new CustomItem(groundItemEntity, description.Label);
                if (isNewItem || pricesChanged)
                    GetValue(customItem, allowLeagueFallback: true);

                result.Add(new ItemOnGround(customItem, GroundItemProcessingType.WorldItem, description.ClientRect, description.Entity.Id));
            }
        }
        var slowGroundItems = _slowGroundItems.Value;
        if (pricesChanged)
            GetValue(slowGroundItems.Select(x => x.Item), allowLeagueFallback: true);
        result.AddRange(slowGroundItems);
        foreach (var id in _soundPlayedTracker.Keys.Except(result.Select(x => x.Item.EntityId)).ToList())
        {
            _soundPlayedTracker.Remove(id);
        }
        return result;
    }

    private List<ItemOnGround> GetItemsOnGroundSlow()
    {
        var labelsOnGround = GameController.IngameState.IngameUi.ItemsOnGroundLabelsVisible;
        var result = new List<ItemOnGround>();
        foreach (var labelOnGround in labelsOnGround)
        {
            var item = labelOnGround.ItemOnGround;
            if (item != null &&
                item.TryGetComponent<HeistRewardDisplay>(out var heistReward) &&
                heistReward.RewardItem is { IsValid: true } heistItemEntity)
            {
                result.Add(new ItemOnGround(new CustomItem(heistItemEntity, labelOnGround.Label), GroundItemProcessingType.HeistReward, null));
            }
        }

        GetValue(result.Select(x => x.Item), allowLeagueFallback: true);

        return result;
    }

    // TODO: Get hovered items && items from inventory - Getting hovered item  will become useful later on

    public override void Render()
    {
        #region Reset All Data

        StashTabValue = 0;
        InventoryTabValue = 0;
        HoveredItem = null;
        HoveredItemTooltipRect = null;
        SyncCurrentLeague();

        if (_downloader.ActiveLeague == null)
            return;

        // Check the refresh timer even while the active market's prices are loading.
        if (Settings.DataSourceSettings.AutoReload && Settings.DataSourceSettings.LastUpdateTime.AddMinutes(Settings.DataSourceSettings.ReloadPeriod.Value) < DateTime.Now)
        {
            _downloader.StartDataReload(forceRefresh: true);
            Settings.DataSourceSettings.LastUpdateTime = DateTime.Now;
        }

        if (CollectedData == null)
            return;

        if (_inspectedItem != null)
        {
            GameController.InspectObject(_inspectedItem, "Ninja pricer hovered item");
        }

        StashPanel = (GameController.Game.IngameState.IngameUi.StashElement, GameController.Game.IngameState.IngameUi.GuildStashElement) switch
        {
            ({ IsVisible: false }, { IsVisible: true, IsValid: true } gs) => gs,
            var (s, _) => s
        };
        InventoryPanel = GameController.Game.IngameState.IngameUi.InventoryPanel;
        HagglePanel = GameController.Game.IngameState.IngameUi.HaggleWindow;

        #endregion

        if (Settings.DebugSettings.EnableDebugLogging) LogMessage($"{GetCurrentMethod()}.Loop() is Alive", 5, Color.LawnGreen);

        if (Settings.DebugSettings.EnableDebugLogging)
            LogMessage($"{GetCurrentMethod()}: Active league market: {_downloader.ActiveLeague}", 5, Color.White);

        var tabType = StashPanel.VisibleStash?.InvType;

        // Everything is updated, lets check if we should draw
        if (ShouldUpdateValues())
        {
            var isRitualRewardList = false;
            // Format stash items
            ItemList = StashPanel.IsVisible && tabType != null ? StashPanel.VisibleStash?.VisibleInventoryItems?.ToList() ?? [] : [];
            if (ItemList.Count == 0)
            {
                if (Settings.LeagueSpecificSettings.ShowRitualWindowPrices &&
                    GameController.Game.IngameState.IngameUi.RitualWindow is { IsVisible: true, Items: { Count: > 0 } ritualItems })
                {
                    ItemList = ritualItems;
                    isRitualRewardList = true;
                }
                else if (Settings.LeagueSpecificSettings.ShowPurchaseWindowPrices &&
                         GameController.Game.IngameState.IngameUi.PurchaseWindow?.TabContainer?.VisibleStash is { IsVisible: true, VisibleInventoryItems: { Count: > 0 } purchaseWindowItems })
                {
                    ItemList = purchaseWindowItems.ToList();
                }
                else if (Settings.LeagueSpecificSettings.ShowPurchaseWindowPrices &&
                         GameController.Game.IngameState.IngameUi.PurchaseWindowHideout?.TabContainer?.VisibleStash is { IsVisible: true, VisibleInventoryItems: { Count: > 0 } hideoutPurchaseWindowItems })
                {
                    ItemList = hideoutPurchaseWindowItems.ToList();
                }
            }

            FormattedItemList = FormatItems(ItemList);

            if (Settings.DebugSettings.EnableDebugLogging)
                LogMessage($"{GetCurrentMethod()}.Render() Looping if (ShouldUpdateValues())", 5,
                    Color.LawnGreen);

            foreach (var item in FormattedItemList)
                GetValue(item, allowLeagueFallback: isRitualRewardList && item.Rarity == ItemRarity.Unique);
        }

        // Gather all information needed before rendering as we only want to iterate through the list once
        ItemsToDrawList = [];
        foreach (var item in FormattedItemList)
        {
            if (item == null || item.Element.Address == 0) continue; // Item is fucked, skip
            if (!item.Element.IsVisible && item.ItemType != ItemTypes.None)
                continue; // Disregard non visible items as that usually means they aren't part of what we want to look at

            StashTabValue += item.PriceData.MinChaosValue;
            ItemsToDrawList.Add(item);
        }
        if (InventoryPanel.IsVisible)
        {
            if (ShouldUpdateValuesInventory())
            {
                // Format Inventory Items
                InventoryItemList = GetInventoryItems();
                FormattedInventoryItemList = FormatItems(InventoryItemList);

                if (Settings.DebugSettings.EnableDebugLogging)
                    LogMessage($"{GetCurrentMethod()}.Render() Looping if (ShouldUpdateValuesInventory())", 5,
                        Color.LawnGreen);

                GetValue(FormattedInventoryItemList);
            }

            // Gather all information needed before rendering as we only want to iterate through the list once
            InventoryItemsToDrawList = new List<CustomItem>();
            foreach (var item in FormattedInventoryItemList)
            {
                if (item == null || item.Element.Address == 0) continue; // Item is fucked, skip
                if (!item.Element.IsVisible && item.ItemType != ItemTypes.None)
                    continue; // Disregard non visible items as that usually means they aren't part of what we want to look at

                InventoryTabValue += item.PriceData.MinChaosValue;
                InventoryItemsToDrawList.Add(item);
            }
        }

        GetHoveredItem(); // Get information for the hovered item
        DrawGraphics();
    }

    public void DrawGraphics()
    {
        ProcessItemsOnGround();
        ProcessTradeWindow();
        ProcessHoveredItem();
        VisibleInventoryValue();
        ProcessExchangeCurrencyPicker();
        var showRitualPrices = Settings.LeagueSpecificSettings.ShowRitualWindowPrices &&
            GameController.IngameState.IngameUi.RitualWindow is { IsVisible: true };

        if (StashPanel.IsVisible)
        {
            VisibleStashValue();

            var tabType = StashPanel.VisibleStash?.InvType;
            var layout = Settings.StashValueSettings.GetPriceOverlayLayout(tabType);
            if (!Settings.PriceOverlaySettings.Show ||
                Settings.PriceOverlaySettings.DoNotDrawWhileAnItemIsHovered && HoveredItem != null ||
                !layout.Enabled) return;

            foreach (var customItem in ItemsToDrawList.Where(customItem => customItem.ItemType != ItemTypes.None))
            {
                PriceBoxOverItem(customItem, null, null, null, layout);
            }
        }
        else if (showRitualPrices ||
                 Settings.LeagueSpecificSettings.ShowPurchaseWindowPrices && (GameController.IngameState.IngameUi.PurchaseWindow.IsVisible ||
                                                                              GameController.IngameState.IngameUi.PurchaseWindowHideout.IsVisible))
        {
            if (!Settings.PriceOverlaySettings.Show || Settings.PriceOverlaySettings.DoNotDrawWhileAnItemIsHovered && HoveredItem != null) return;
            foreach (var customItem in ItemsToDrawList.Where(customItem => customItem.ItemType != ItemTypes.None))
            {
                DrawItemPriceInline(customItem, showRitualPrices && customItem.Rarity == ItemRarity.Unique);
            }
        }
    }

    private void ProcessExchangeCurrencyPicker()
    {
        if (GameController.IngameState.IngameUi.CurrencyExchangePanel?.CurrencyPicker is { IsValid: true, IsVisible: true } picker)
        {
            var pickerRect = picker.OptionContainer.GetClientRectCache;
            var anyIntersect = false;
            Element tooltip = null;
            if (GameController.Game.IngameState.UIHover is { Address: not 0, IsValid: true } hover &&
                hover.Tooltip is { IsValid: true, IsVisible: true } foundTooltip)
            {
                tooltip = foundTooltip;
            }

            foreach (var currencyOption in picker.Options)
            {
                var optionRect = currencyOption.GetClientRectCache;
                if (pickerRect.Contains(optionRect.TopLeft))
                {
                    anyIntersect = true;
                    if (currencyOption.ItemType is { } itemType)
                    {
                        var item = new CustomItem(itemType);
                        GetValue(item);
                        var topRight = optionRect.TopRight;
                        var bottomRight = optionRect.BottomRight;
                        var typePrice = item.PriceData.MinChaosValue;
                        {
                            var text = ConvertToVisual(typePrice).FormatNumber(Settings.VisualPriceSettings.SignificantDigits.Value);
                            var textSize = Graphics.MeasureText(text);
                            var textRect = new RectangleF(topRight.X - textSize.X, topRight.Y, textSize.X, textSize.Y);
                            if ((HoveredItemTooltipRect?.Intersects(textRect) ?? false) ||
                                (tooltip?.GetClientRectCache.Intersects(textRect) ?? false))
                            {
                                continue;
                            }

                            var color = Settings.VisualPriceSettings.FontColor.Value;
                            Graphics.DrawTextWithBackground(text, topRight, color, FontAlign.Right, Color.Black);
                        }

                        if (currencyOption.Owned is > 0 and var owned)
                        {
                            var totalOwned = typePrice * owned;
                            var totalOwnedVisual = ConvertToVisual(totalOwned);
                            var text2 = $"Owned: {totalOwnedVisual.FormatNumber(Settings.VisualPriceSettings.SignificantDigits.Value)}";
                            var textSize2 = Graphics.MeasureText(text2);
                            var textRect2 = new RectangleF(bottomRight.X - textSize2.X, bottomRight.Y - textSize2.Y, textSize2.X, textSize2.Y);
                            if ((HoveredItemTooltipRect?.Intersects(textRect2) ?? false) ||
                                (tooltip?.GetClientRectCache.Intersects(textRect2) ?? false))
                            {
                                continue;
                            }
                            
                            Graphics.DrawTextWithBackground(text2, textRect2.TopLeft, totalOwned >= Settings.VisualPriceSettings.ValuableColorThreshold
                                ? Settings.VisualPriceSettings.ValuableColor
                                : Settings.VisualPriceSettings.FontColor, Color.Black);
                        }
                    }
                }
                else if (anyIntersect)
                {
                    break;
                }
            }
        }
    }

    private string FormatInlinePrice(RelevantPriceData price, bool showUniqueRange)
    {
        var digits = Settings.VisualPriceSettings.SignificantDigits.Value;
        if (showUniqueRange)
            return IsPositivePrice(price.MinChaosValue) ? FormatPriceRange(price, digits) : "?";

        return ConvertToVisual(price.MinChaosValue).FormatNumber(digits);
    }

    private void DrawItemPriceInline(CustomItem customItem, bool showUniqueRange)
    {
        var price = customItem.PriceData;
        var text = customItem.Rarity == ItemRarity.Unique && !customItem.IsIdentified &&
            price.RollReference != null && IsPositivePrice(price.MinChaosValue)
            ? FormatPriceRange(price, Settings.VisualPriceSettings.SignificantDigits.Value)
            : FormatInlinePrice(price, showUniqueRange);
        var textSize = Graphics.MeasureText(text);
        var topRight = customItem.Element.GetClientRectCache.TopRight;
        if (HoveredItemTooltipRect?.Intersects(new RectangleF(topRight.X - textSize.X, topRight.Y, textSize.X, textSize.Y)) ?? false)
        {
            return;
        }

        var (textColor, backgroundColor) = GetOverlayColors(price.MinChaosValue);
        if (showUniqueRange)
            textColor = GetFallbackPriceColor(price, textColor);
        var textCenter = new Vector2(topRight.X - textSize.X / 2, topRight.Y);
        Graphics.DrawTextWithBackground(text,
            textCenter,
            textColor, FontAlign.Center, backgroundColor);
    }

    private void ProcessHoveredItem()
    {
        if (!Settings.HoveredItemSettings.Show) return;
        if (HoveredItem == null) return;
        if (HoveredItem.ItemType == ItemTypes.None)
        {
            if (!Settings.DebugSettings.EnableDebugLogging) return;

            if (ImGui.BeginTooltip())
            {
                ImGui.Text($"ItemType: {HoveredItem.ItemType}");
                ImGui.Text($"UniqueName: {HoveredItem.UniqueName}");
                ImGui.Text($"BaseName: {HoveredItem.BaseName}");
                ImGui.Text($"ClassName: {HoveredItem.ClassName}");
                ImGui.Text($"Path: {HoveredItem.Path}");
                ImGui.Text($"Rarity: {HoveredItem.Rarity}");
                ImGui.EndTooltip();
            }

            return;
        }
        var textSections = new List<string> { "" };
        void AddSection() => textSections.Add("");
        void AddText(string text) => textSections[^1] += text;

        var changeText = $"Change in last 7 Days: {HoveredItem.PriceData.ChangeInLast7Days:+#;-#;0}%";
        var changeTextLength = changeText.Length - 1;
        var sectionBreak = $"\n{new string('-', changeTextLength)}\n";
        if (Math.Abs(HoveredItem.PriceData.ChangeInLast7Days) > 0.5)
        {
            AddText(changeText);
        }

        var price = HoveredItem.PriceData;
        var priceInExalt = price.MinChaosValue;
        var chaosRate = price.FallbackChaosRate ?? ChaosPrice;
        var showInChaos = UseChaosDisplay(chaosRate);
        var divineRate = DivinePrice;
        var priceInDivines = IsPositivePrice(divineRate) ? priceInExalt / divineRate : 0;
        var priceInChaos = IsPositivePrice(chaosRate) ? priceInExalt / chaosRate : 0;
        var priceInDivinesText = priceInDivines.FormatNumber(2);
        var priceInChaosText = priceInChaos.FormatNumber(2);

        void AddPrimaryPrice(int stackSize = 0, double maxExaltValue = 0) =>
            AddText("\n" + FormatTooltipPrice(priceInExalt, showInChaos ? chaosRate : 0,
                Settings.VisualPriceSettings.MaximalValueForFractionalDisplay, stackSize, maxExaltValue));

        AddSection();
        switch (HoveredItem.ItemType)
        {
            case ItemTypes.Currency:
            case ItemTypes.Essence:
            case ItemTypes.Rune:
            case ItemTypes.Fragment:
            case ItemTypes.Catalyst:
            case ItemTypes.Delirium:
            case ItemTypes.DivinationCard:
            case ItemTypes.Ultimatum:
            case ItemTypes.Expedition:
            case ItemTypes.Talisman:
            case ItemTypes.Omen:
            case ItemTypes.Abyss:
            case ItemTypes.Verisium:
            case ItemTypes.Idol:
                var stackSize = Math.Max(1, HoveredItem.CurrencyInfo.StackSize);
                if (showInChaos)
                    AddPrimaryPrice(stackSize);

                if (priceInDivines >= 0.1)
                {
                    var divinePerItem = priceInDivines / stackSize;
                    AddText(divinePerItem >= 0.1
                        ? $"\nDivine: {priceInDivinesText}d ({divinePerItem.FormatNumber(2)}d per one)"
                        : $"\nDivine: {priceInDivinesText}d");

                    if (!showInChaos && priceInChaos > 0)
                    {
                        var chaosPerItem = priceInChaos / stackSize;
                        AddText(chaosPerItem >= 0.1
                            ? $"\nChaos: {priceInChaosText}c ({chaosPerItem.FormatNumber(2)}c per one)"
                            : $"\nChaos: {priceInChaosText}c");
                    }
                }

                if (!showInChaos)
                    AddPrimaryPrice(stackSize);
                break;
            case ItemTypes.UniqueAccessory:
            case ItemTypes.UniqueArmour:
            case ItemTypes.UniqueFlask:
            case ItemTypes.UniqueJewel:
            case ItemTypes.UniqueWeapon:
            case ItemTypes.UniqueCharm:
            case ItemTypes.UniqueTablet:
            case ItemTypes.Relic:
                if (HoveredItem.UniqueNameCandidates.Any())
                {
                    AddText(HoveredItem.UniqueNameCandidates.Count == 1
                        ? $"\nIdentified as: {HoveredItem.UniqueNameCandidates.First()}"
                        : $"\nIdentified as one of:\n{string.Join('\n', HoveredItem.UniqueNameCandidates.Select(x => $"{x}"))}");
                }

                if (price.RollReference is { } sample && sample.IsCurrent(DateTimeOffset.UtcNow))
                {
                    AddText($"\nR: {sample.Condition}\nAsking from {sample.Chaos.FormatNumber(2)}c ({sample.Sellers} sellers, {sample.CheckedUtc:dd MMM})");
                }
                if (HoveredItem.Rarity == ItemRarity.Unique && !IsPositivePrice(priceInExalt))
                {
                    if (Settings.UniqueIdentificationSettings.ShowWarningTextForUnknownUniques &&
                        !Settings.ValuationDisablingSettings.IsValuationDisabled(HoveredItem.ItemType))
                        AddText("\nNo quote for this variant. Check Trade.");
                    break;
                }
                AddSection();
                if (showInChaos)
                    AddPrimaryPrice(maxExaltValue: price.MaxChaosValue);

                if (priceInDivines >= 0.1)
                {
                    var maxDivinePriceText = (price.MaxChaosValue / divineRate).FormatNumber(2);
                    AddText(priceInDivinesText != maxDivinePriceText
                        ? $"\nDivine: {priceInDivinesText}d - {maxDivinePriceText}d"
                        : $"\nDivine: {priceInDivinesText}d");
                }

                if (!showInChaos && priceInChaos >= 0.1)
                {
                    var maxChaosPriceText = (price.MaxChaosValue / chaosRate).FormatNumber(2);
                    AddText(priceInChaosText != maxChaosPriceText
                        ? $"\nChaos: {priceInChaosText}c - {maxChaosPriceText}c"
                        : $"\nChaos: {priceInChaosText}c");
                }

                if (!showInChaos)
                    AddPrimaryPrice(maxExaltValue: price.MaxChaosValue);
                break;
            case ItemTypes.SkillGem:
            case ItemTypes.UncutGem:
            case ItemTypes.Tablet:
                if (showInChaos)
                    AddPrimaryPrice();

                if (priceInDivines >= 0.1)
                    AddText($"\nDivine: {priceInDivinesText}d");

                if (!showInChaos)
                {
                    AddPrimaryPrice();
                    if (priceInChaos > 0)
                        AddText($"\nChaos: {priceInChaosText}c");
                }
                break;
        }

        if (Settings.DebugSettings.EnableDebugLogging)
        {
            AddSection();
            AddText($"\nItemType: {HoveredItem.ItemType}"
                    + $"\nDetailsId: {HoveredItem.PriceData.DetailsId}"
                    + $"\nBaseName: {HoveredItem.BaseName}"
                    + $"\nClassName: {HoveredItem.ClassName}"
                    + $"\nPath: {HoveredItem.Path}"
                    + $"\nUniqueName: {HoveredItem.UniqueName}"
                    + $"\nRarity: {HoveredItem.Rarity}"
            );
        } 
                
        if (Settings.LeagueSpecificSettings.ShowArtifactChaosPrices)
        {
            if (TryGetArtifactPrice(HoveredItem, out var amount, out var artifactName))
            {
                AddSection();
                var artifactPrice = ConvertToVisual(priceInExalt / amount * 100, chaosRate);
                AddText($"\nArtifact price: ({artifactPrice.FormatNumber(2)}{(showInChaos ? "c" : "ex")} per 100 {artifactName})");
            }
        }

        var tooltipText = string.Join(sectionBreak, textSections.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
        if (!string.IsNullOrWhiteSpace(tooltipText))
        {
            ImGui.BeginTooltip();
            var hoverTextColor = priceInExalt >= Settings.VisualPriceSettings.ExtraValuableColorThreshold.Value
                ? Settings.VisualPriceSettings.ExtraValuableColor
                : priceInExalt >= Settings.VisualPriceSettings.ValuableColorThreshold.Value
                    ? Settings.VisualPriceSettings.ValuableColor
                    : priceInExalt >= Settings.VisualPriceSettings.SemiValuableColorThreshold.Value
                        ? Settings.VisualPriceSettings.SemiValuableColor
                        : null;
            if (hoverTextColor != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, hoverTextColor.Value.ToImgui());
            }

            ImGui.TextUnformatted(tooltipText);
            if (hoverTextColor != null)
            {
                ImGui.PopStyleColor();
            }

            ImGui.EndTooltip();
        }
    }

    private void VisibleStashValue()
    {
        try
        {
            if (!Settings.StashValueSettings.Show || !StashPanel.IsVisible) return;
            {
                var pos = new Vector2(Settings.StashValueSettings.PositionX.Value, Settings.StashValueSettings.PositionY.Value);
                var exaltValue = StashTabValue;
                var topValueItems = GetTopValueItems(ItemsToDrawList)
                    .Take(Settings.StashValueSettings.TopValuedItemCount.Value)
                    .ToList();

                DrawWorthWidget(exaltValue, pos, Settings.VisualPriceSettings.SignificantDigits.Value, Settings.VisualPriceSettings.FontColor, Settings.StashValueSettings.EnableBackground,
                    topValueItems);
            }
        }
        catch (Exception e)
        {
            // ignored
            if (Settings.DebugSettings.EnableDebugLogging)
            {
                LogMessage("Error in: VisibleStashValue, restart PoEHUD.", 5, Color.Red);
                LogMessage(e.ToString(), 5, Color.Orange);
            }
        }
    }

    private static IEnumerable<CustomItem> GetTopValueItems(List<CustomItem> items)
    {
        return items
            .Where(x => x.PriceData.MinChaosValue != 0)
            .GroupBy(x => (x.PriceData.DetailsId, x.BaseName, x.UniqueName, x.ItemType))
            .Select(group => new CustomItem
            {
                PriceData = { MinChaosValue = group.Sum(i => i.PriceData.MinChaosValue) },
                CurrencyInfo = { StackSize = group.Sum(i => i.CurrencyInfo.StackSize) },
                BaseName = string.IsNullOrWhiteSpace(group.Key.UniqueName) 
                    ? group.Key.BaseName 
                    : group.Key.UniqueName,
            })
            .OrderByDescending(x => x.PriceData.MinChaosValue);
    }

    private void DrawWorthWidget(double exaltValue, Vector2 pos, int significantDigits, Color textColor, bool drawBackground, List<CustomItem> topValueItems) => DrawWorthWidget("", false, exaltValue, pos, significantDigits, textColor, drawBackground, topValueItems);
    private void DrawWorthWidget(string initialString, bool indent, double exaltValue, Vector2 pos, int significantDigits, Color textColor, bool drawBackground, List<CustomItem> topValueItems)
    {
        var padding = indent ? "\t" : "";
        var chaosRate = ChaosPrice;
        var divineRate = DivinePrice;
        var showInChaos = UseChaosDisplay(chaosRate);
        var label = showInChaos ? "Chaos" : "Exalt";
        var text = $"{initialString}{padding}{label}: {ConvertToVisual(exaltValue, chaosRate).FormatNumber(significantDigits)}";
        if (IsPositivePrice(divineRate))
            text += $"\n{padding}Divine: {(exaltValue / divineRate).FormatNumber(significantDigits)}";
        if (!showInChaos && IsPositivePrice(chaosRate))
            text += $"\n{padding}Chaos: {(exaltValue / chaosRate).FormatNumber(significantDigits)}";

        if (topValueItems.Count > 0)
        {
            var topValues = topValueItems.Select(item =>
                (Item: item, Value: ConvertToVisual(item.PriceData.MinChaosValue, chaosRate).FormatNumber(2, forceDecimals: true))).ToList();
            var valueWidth = topValues.Max(x => x.Value.Length);
            var topValuedTexts = string.Join("\n",
                topValues.Select(x => $"{x.Value.PadLeft(valueWidth)}: {x.Item}" +
                                      (x.Item.CurrencyInfo.StackSize > 0 ? $" ({x.Item.CurrencyInfo.StackSize})" : null)));
            text += $"\nTop value:\n{topValuedTexts}";
        }

        var box = Graphics.DrawText(text, pos, textColor);
        if (drawBackground)
        {
            Graphics.DrawBox(pos, pos + new Vector2(box.X, box.Y), Color.Black);
        }
    }

    private void VisibleInventoryValue()
    {
        try
        {
            var inventory = GameController.Game.IngameState.IngameUi.InventoryPanel;
            if (!Settings.InventoryValueSettings.Show.Value || !inventory.IsVisible) return;
            {
                var pos = new Vector2(Settings.InventoryValueSettings.PositionX.Value, Settings.InventoryValueSettings.PositionY.Value);
                DrawWorthWidget(InventoryTabValue, pos, Settings.VisualPriceSettings.SignificantDigits.Value, Settings.VisualPriceSettings.FontColor, false, []);
            }
        }
        catch (Exception e)
        {
            // ignored
            if (Settings.DebugSettings.EnableDebugLogging)
            {

                LogMessage("Error in: VisibleInventoryValue, restart PoEHUD.", 5, Color.Red);
                LogMessage(e.ToString(), 5, Color.Orange);
            }
        }
    }

    private (Color TextColor, Color BackgroundColor) GetOverlayColors(double exaltValue)
    {
        if (exaltValue >= Settings.VisualPriceSettings.ExtraValuableColorThreshold.Value)
        {
            return (Settings.VisualPriceSettings.ExtraValuableColor, Settings.VisualPriceSettings.ExtraValuableBackgroundColor);
        }

        if (exaltValue >= Settings.VisualPriceSettings.ValuableColorThreshold.Value)
        {
            return (Settings.VisualPriceSettings.ValuableColor, Settings.VisualPriceSettings.BackgroundColor);
        }

        if (exaltValue >= Settings.VisualPriceSettings.SemiValuableColorThreshold.Value)
        {
            return (Settings.VisualPriceSettings.SemiValuableColor, Settings.VisualPriceSettings.BackgroundColor);
        }

        return (Settings.VisualPriceSettings.FontColor, Settings.VisualPriceSettings.BackgroundColor);
    }

    private bool UseChaosDisplay(double chaosRate) =>
        Settings.VisualPriceSettings.ShowPricesInChaos && IsPositivePrice(chaosRate);

    private double ConvertToVisual(double exaltValue, double? fallbackChaosRate = null)
    {
        var chaosRate = fallbackChaosRate ?? ChaosPrice;
        return UseChaosDisplay(chaosRate) ? exaltValue / chaosRate : exaltValue;
    }

    private static string FormatTooltipPrice(double exaltValue, double chaosRate, float fractionalLimit,
        int stackSize = 0, double maxExaltValue = 0)
    {
        var inChaos = IsPositivePrice(chaosRate);
        var divisor = inChaos ? chaosRate : 1;
        var label = inChaos ? "Chaos" : "Exalt";
        var suffix = inChaos ? "c" : "ex";
        var value = (exaltValue / divisor).FormatNumber(2, fractionalLimit);
        var text = $"{label}: {value}{suffix}";

        if (maxExaltValue > exaltValue)
        {
            var max = (maxExaltValue / divisor).FormatNumber(2, fractionalLimit);
            if (max != value)
                text += $" - {max}{suffix}";
        }

        if (stackSize > 0)
        {
            var perItem = (exaltValue / divisor / stackSize).FormatNumber(2, fractionalLimit);
            text += $" ({perItem}{suffix} per one)";
        }

        return text;
    }

    private void PriceBoxOverItem(CustomItem item, RectangleF? containerBox, Color? textColor = null, Color? backgroundColor = null, StashPriceOverlayLayout layout = null)
    {
        var itemValue = item.PriceData.MinChaosValue;

        if (Settings.PriceOverlaySettings.ShowAboveMinValueOnly && Settings.PriceOverlaySettings.MinValueForDisplay >= itemValue) return;

        layout ??= new StashPriceOverlayLayout();

        var box = item.Element.GetClientRect();
        var h = Math.Abs(Settings.PriceOverlaySettings.BoxHeight.Value);

        const float gap = 2f;
        var barTopY = (layout.Vertical, layout.Edge) switch
        {
            (PriceOverlayVertical.Top, PriceOverlayEdge.Outside) => box.Top - gap - h,
            (PriceOverlayVertical.Top, PriceOverlayEdge.Inside) => box.Top + gap,
            (PriceOverlayVertical.Bottom, PriceOverlayEdge.Outside) => box.Bottom + gap,
            (PriceOverlayVertical.Bottom, PriceOverlayEdge.Inside) => box.Bottom - gap - h,
            _ => throw new ArgumentOutOfRangeException(nameof(layout), $"{layout.Vertical}, {layout.Edge}", "Unexpected price overlay layout.")
        };

        var drawBox = new RectangleF(box.X, barTopY, box.Width, h);

        (containerBox ?? default).Contains(ref drawBox, out var contains);
        if (containerBox != null && !contains || (HoveredItemTooltipRect?.Intersects(drawBox) ?? false)) return;
        var overlayColors = GetOverlayColors(item.PriceData.MinChaosValue);
        Graphics.DrawBox(drawBox, backgroundColor ?? overlayColors.BackgroundColor);
        var textPosition = new Vector2(drawBox.Center.X, drawBox.Center.Y - ImGui.GetTextLineHeight() / 2);

        if (Settings.PriceOverlaySettings.ShowUnitValue)
        {
            itemValue /= item.CurrencyInfo.StackSize;
            if (itemValue < Settings.PriceOverlaySettings.UnitValueHintThreshold) textColor = Color.Red;
        }

        var itemValueVisual = ConvertToVisual(itemValue, item.PriceData.FallbackChaosRate);
        Graphics.DrawText(itemValueVisual.FormatNumber(Settings.VisualPriceSettings.SignificantDigits.Value), textPosition, textColor ?? overlayColors.TextColor, FontAlign.Center);
    }

    private void ProcessTradeWindow()
    {
        if (!Settings.TradeWindowSettings.Show) return;

        var (yourItems, theirItems, element) =
            (GameController.IngameState.IngameUi.TradeWindow,
             GameController.IngameState.IngameUi.SellWindow,
             GameController.IngameState.IngameUi.SellWindowHideout)
                switch
                {
                    ({ IsVisible: true } trade, _, _) => (trade.YourOffer, trade.OtherOffer, trade.SellDialog),
                    (_, { IsVisible: true } sell, _) => (sell.YourOfferItems, sell.OtherOfferItems, sell.SellDialog),
                    (_, _, { IsVisible: true } sellHideout) => (sellHideout.YourOfferItems, sellHideout.OtherOfferItems, sellHideout.SellDialog),
                    (_, _, _) => (null, null, null),
                };
        if (yourItems == null || theirItems == null || element == null || yourItems.Count + theirItems.Count == 0)
        {
            return;
        }

        var yourFormattedItems = GetValue(FormatItems(yourItems));
        var theirFormatterItems = GetValue(FormatItems(theirItems));
        var yourTradeWindowValue = yourFormattedItems.Sum(x => x.PriceData.MinChaosValue);
        var theirTradeWindowValue = theirFormatterItems.Sum(x => x.PriceData.MinChaosValue);
        var textPosition = new Vector2(element.GetClientRectCache.Right, element.GetClientRectCache.Center.Y - ImGui.GetTextLineHeight() * 3) 
                         + new Vector2(Settings.TradeWindowSettings.OffsetX, Settings.TradeWindowSettings.OffsetY);
        DrawWorthWidget("Theirs\n", true, theirTradeWindowValue, textPosition, 2, Settings.VisualPriceSettings.FontColor, true, []);
        textPosition.Y += ImGui.GetTextLineHeight() * 3;
        var diff = theirTradeWindowValue - yourTradeWindowValue;
        DrawWorthWidget("Profit/Loss\n", true, diff, textPosition, 2, diff switch { > 0 => Color.Green, 0 => Settings.VisualPriceSettings.FontColor, < 0 => Color.Red, double.NaN => Color.Purple }, true, []);
        textPosition.Y += ImGui.GetTextLineHeight() * 3;
        DrawWorthWidget("Yours\n", true, yourTradeWindowValue, textPosition, 2, Settings.VisualPriceSettings.FontColor, true, []);
    }

    private static Color GetFallbackPriceColor(RelevantPriceData price, Color defaultColor)
    {
        return price.FallbackChaosRate != null ? Color.LightSkyBlue : defaultColor;
    }

    private string FormatPriceRange(RelevantPriceData price, int significantDigits = 2)
        => PriceRangeText(price, significantDigits, Settings.VisualPriceSettings.ShowPricesInChaos,
            price.FallbackChaosRate ?? ChaosPrice);

    internal static string PriceRangeText(RelevantPriceData price, int significantDigits, bool showInChaos, double chaosRate)
    {
        var divisor = showInChaos && IsPositivePrice(chaosRate) ? chaosRate : 1;
        var text = (price.MinChaosValue / divisor).FormatNumber(significantDigits);
        if (price.MaxChaosValue > price.MinChaosValue)
            text += $"-{(price.MaxChaosValue / divisor).FormatNumber(significantDigits)}";
        else if (price.FallbackChaosRate == null && price.RollReference is { } sample && sample.IsCurrent(DateTimeOffset.UtcNow) &&
                 IsPositivePrice(chaosRate) && sample.Chaos * chaosRate > price.MinChaosValue)
        {
            var high = (sample.Chaos * chaosRate / divisor).FormatNumber(significantDigits);
            if (high != text) text += $"-{high}R";
        }

        if (price.FallbackChaosRate != null)
            text += showInChaos && !IsPositivePrice(chaosRate) ? " ex [L]" : " [L]";

        return text;
    }

    internal static string VisibleUniquePriceText(RelevantPriceData price, bool showInChaos, double chaosRate)
    {
        var inChaos = showInChaos && IsPositivePrice(chaosRate);
        var value = (price.MinChaosValue > 0 ? price.MinChaosValue : price.MaxChaosValue) / (inChaos ? chaosRate : 1);
        // Keep small, positive prices distinct from a quoted zero.
        var digits = value is > 0 and < 0.1 ? Math.Min(10, 2 - (int)Math.Floor(Math.Log10(value))) : 2;
        var text = PriceRangeText(price, digits, inChaos, chaosRate);
        return showInChaos && !inChaos ? text + " ex" : text;
    }

    private static void DrawConfirmedAlert(RectangleF box)
    {
        if (!(box.Width > 0 && box.Height > 0) || !float.IsFinite(box.Left + box.Top + box.Right + box.Bottom))
            return;

        var draw = ImGui.GetBackgroundDrawList();
        var topLeft = new Vector2(box.Left, box.Top);
        var bottomRight = new Vector2(box.Right, box.Bottom);
        var start = new Vector2(box.Center.X, box.Top);
        var end = start - new Vector2(0, Math.Clamp(box.Height * 1.5f, 36, 96));
        var glow = Color.FromArgb(95, 255, 40, 10).ToImgui();
        var red = Color.Red.ToImgui();
        var white = Color.White.ToImgui();
        draw.AddLine(start, end, glow, 12);
        draw.AddLine(start, end, red, 5);
        draw.AddLine(start, end, white, 2);
        draw.AddRect(topLeft, bottomRight, glow, 0f, 9f, ImDrawFlags.None);
        draw.AddRect(topLeft, bottomRight, red, 0f, 5f, ImDrawFlags.None);
        draw.AddRect(topLeft, bottomRight, white, 0f, 2f, ImDrawFlags.None);
    }

    private void ProcessDropSound(CustomItem item, uint worldItemId, bool? confirmedAlert)
    {
        if (confirmedAlert == false || (_uniqueDrops.VisibleUniquePrice(item, _downloader.ActiveLeague) != null &&
            (!item.PriceData.HasUniqueQuote || item.PriceData.MaxChaosValue <= 0))) return;
        var sounds = Settings.SoundNotificationSettings;
        if (!sounds.Enabled || !_namedSoundPlayedTracker.CanPlay(worldItemId)) return;

        // A missing rate must not turn a Chaos threshold into an Exalted threshold.
        var chaosRate = item.PriceData.FallbackChaosRate ?? ChaosPrice;
        if (Settings.VisualPriceSettings.ShowPricesInChaos && !IsPositivePrice(chaosRate)) return;
        var dropValue = ConvertToVisual(item.PriceData.MaxChaosValue, chaosRate);
        if (!CurrencySoundCatalog.MeetsPriceThreshold(dropValue, sounds.ValueThreshold.Value)) return;

        var uniqueName = item.Rarity == ItemRarity.Unique
            ? CurrencySoundCatalog.ResolveUniqueName(item.IsIdentified, item.UniqueName, item.UniqueNameCandidates)
            : null;
        var namedFile = CurrencySoundCatalog.Find(_soundFiles, uniqueName);
        if (sounds.PlayCurrencySounds)
            namedFile ??= CurrencySoundCatalog.Find(_uniqueSoundFiles, uniqueName) ??
                          CurrencySoundCatalog.Find(_currencySoundFiles, item.BaseName);

        if (namedFile != null && TryQueueDropSound(namedFile))
        {
            _namedSoundPlayedTracker.Remember(worldItemId);
            return;
        }

        if (!CurrencySoundCatalog.ShouldPlayDefaultSound(sounds.PlayCurrencySounds,
                _currencySoundFiles.Count != 0 || _uniqueSoundFiles.Count != 0, sounds.PlayDefaultSoundWithCurrencySounds) ||
            !_soundPlayedTracker.TryAdd(item.EntityId, true)) return;

        var defaultFile = Path.Join(ConfigDirectory, DefaultWav);
        if (!TryQueueDropSound(defaultFile))
            LogError($"Unable to find {defaultFile}. Reload the sound list to recreate it, or disable sound notifications.");
    }

    private bool TryQueueDropSound(string path) =>
        _dropSounds.TryEnqueue(path, Settings.SoundNotificationSettings.Volume.Value);

    private void ProcessItemsOnGround()
    {
        var sounds = Settings.SoundNotificationSettings;
        if (!Settings.GroundItemSettings.PriceItemsOnGround && !Settings.UniqueIdentificationSettings.ShowRealUniqueNameOnGround &&
            !Settings.GroundItemSettings.PriceHeistRewards && !(sounds.Enabled && (_soundFiles.Count > 1 ||
                sounds.PlayCurrencySounds && (_currencySoundFiles.Count != 0 || _uniqueSoundFiles.Count != 0)))) return;

        // Read once per frame before either rendering path, including during delayed area changes.
        if (sounds.Enabled)
            _namedSoundPlayedTracker.UseArea(GameController.IngameState.Data?.CurrentAreaHash ?? 0);

        if (GameController.IngameState.IngameUi.FullscreenPanels.Any(panel => panel.IsVisible))
        {
            if (sounds.Enabled)
            {
                foreach (var (item, processingType, _, worldItemId) in _groundItems.Value)
                {
                    if (processingType == GroundItemProcessingType.WorldItem && ShowUniqueDrop(item))
                        ProcessDropSound(item, worldItemId, _uniqueDrops.ConfirmedAlert(item, _downloader.ActiveLeague, ChaosPrice));
                }
            }

            return;
        }

        //this window allows us to change the size of the text we draw to the background list
        //yeah, it's weird
        ImGui.Begin("lmao",
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav);
        try
        {
            DrawGroundItems();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawGroundItems()
    {
        var altHeld = ExileCore2.Input.IsKeyDown(System.Windows.Forms.Keys.Menu);
        var drawList = ImGui.GetBackgroundDrawList();
        var tooltipRect = HoveredItemTooltipRect ?? RectangleF.Empty;
        var leftPanelRect = GameController.IngameState.IngameUi.OpenLeftPanel.Address != 0
                                ? GameController.IngameState.IngameUi.OpenLeftPanel.GetClientRectCache
                                : RectangleF.Empty;
        var rightPanelRect = GameController.IngameState.IngameUi.OpenRightPanel.Address != 0
                                 ? GameController.IngameState.IngameUi.OpenRightPanel.GetClientRectCache
                                 : RectangleF.Empty;
        foreach (var (item, processingType, clientRect, worldItemId) in _groundItems.Value)
        {
            var box = clientRect ?? item.Element.GetClientRect();
            switch (processingType)
            {
                case GroundItemProcessingType.WorldItem:
                {
                    var visiblePrice = _uniqueDrops.VisibleUniquePrice(item, _downloader.ActiveLeague);
                    if (visiblePrice == false) break;
                    var showDrop = ShowUniqueDrop(item) && (visiblePrice != true || item.PriceData.MaxChaosValue > 0);
                    var confirmedAlert = _uniqueDrops.ConfirmedAlert(item, _downloader.ActiveLeague, ChaosPrice);
                    if (showDrop)
                        ProcessDropSound(item, worldItemId, confirmedAlert);
                    else if (visiblePrice != true && !_uniqueDrops.PriceBelowMinimum(_downloader.ActiveLeague, item.BaseName, item.PriceData.MinChaosValue, altHeld))
                        break;

                    if (!tooltipRect.Intersects(box) && !leftPanelRect.Intersects(box) && !rightPanelRect.Intersects(box))
                    {
                        var isValuable = showDrop && (confirmedAlert ??
                            item.PriceData.MaxChaosValue >= Settings.VisualPriceSettings.ValuableColorThreshold.Value);
                        if (showDrop && confirmedAlert == true)
                            DrawConfirmedAlert(box);

                        if (Settings.GroundItemSettings.PriceItemsOnGround &&
                            (visiblePrice ?? (Settings.GroundItemSettings.OnlyPriceItemsAboveThreshold
                                ? item.PriceData.MinChaosValue >= Settings.GroundItemSettings.ValueThreshold
                                : item.PriceData.MinChaosValue > 0)) &&
                            (!Settings.GroundItemSettings.OnlyPriceUniquesOnGround || item.Rarity == ItemRarity.Unique))
                        {
                            var s = visiblePrice == true
                                ? VisibleUniquePriceText(item.PriceData, Settings.VisualPriceSettings.ShowPricesInChaos,
                                    item.PriceData.FallbackChaosRate ?? ChaosPrice)
                                : FormatPriceRange(item.PriceData);

                            using (Graphics.SetTextScale(Settings.GroundItemSettings.GroundPriceTextScale))
                            {
                                var textSize = Graphics.MeasureText(s);
                                var textPos = new Vector2(box.Right - textSize.X, box.Top);
                                if (visiblePrice == true)
                                {
                                    // Keep the price clear of the replacement name drawn over unidentified items.
                                    var right = rightPanelRect.Width > 0 ? rightPanelRect.Left : ImGui.GetIO().DisplaySize.X;
                                    var label = new RectangleF(box.Right + 3, box.Top, textSize.X, textSize.Y);
                                    if (label.Right <= right && !label.Intersects(tooltipRect))
                                        textPos.X = label.Left;
                                    else if (box.Left - textSize.X - 3 >= leftPanelRect.Right)
                                        textPos.X = box.Left - textSize.X - 3;
                                }
                                Graphics.DrawBox(textPos, textPos + textSize, Settings.GroundItemSettings.GroundPriceBackgroundColor);
                                var defaultColor = isValuable ? Settings.VisualPriceSettings.ValuableColor : Settings.VisualPriceSettings.FontColor;
                                Graphics.DrawText(s, textPos, GetFallbackPriceColor(item.PriceData, defaultColor));
                            }
                        }

                        if (showDrop && Settings.UniqueIdentificationSettings.ShowRealUniqueNameOnGround && !item.IsIdentified && item.Rarity == ItemRarity.Unique)
                        {
                            float GetRatio(string text)
                            {
                                var textSize = Graphics.MeasureText(text);
                                return Math.Min(box.Width * Settings.UniqueIdentificationSettings.UniqueLabelSize / textSize.X, (box.Height - 2) / textSize.Y);
                            }

                            void DrawOnItemLabel(float scale, string text, Color backgroundColor, Color textColor)
                            {
                                // ImGui aborts on invalid font sizes from transient ground labels.
                                if (!(scale > 0) || !float.IsFinite(scale))
                                    return;

                                ImGui.PushFont(null, ImGui.GetStyle().FontSizeBase * scale);
                                try
                                {
                                    var newTextSize = ImGui.CalcTextSize(text);
                                    var textPosition = box.Center - newTextSize / 2;
                                    var (backgroundLeft, backgroundRight) = Settings.UniqueIdentificationSettings.BackgroundCoversWholeLabel
                                        ? (box.Left + 1, box.Right - 1)
                                        : (textPosition.X, textPosition.X + newTextSize.X);
                                    drawList.AddRectFilled(new Vector2(backgroundLeft, box.Top + 1), new Vector2(backgroundRight, box.Bottom - 1), backgroundColor.ToImgui());
                                    drawList.AddText(textPosition, textColor.ToImgui(), text);
                                }
                                finally
                                {
                                    ImGui.PopFont();
                                }
                            }

                            if (item.UniqueNameCandidates.Any())
                            {
                                if (Settings.UniqueIdentificationSettings.OnlyShowRealUniqueNameForValuableUniques && !isValuable)
                                {
                                    continue;
                                }

                                var textColor = isValuable ? Settings.UniqueIdentificationSettings.ValuableUniqueItemNameTextColor : Settings.UniqueIdentificationSettings.UniqueItemNameTextColor;
                                var backgroundColor = isValuable
                                    ? Settings.UniqueIdentificationSettings.ValuableUniqueItemNameBackgroundColor
                                    : Settings.UniqueIdentificationSettings.UniqueItemNameBackgroundColor;
                                var (text, ratio) = Enumerable.Range(1, item.UniqueNameCandidates.Count).Select(perOneLine =>
                                        string.Join('\n', MoreLinq.Extensions.BatchExtension.Batch(item.UniqueNameCandidates, perOneLine)
                                            .Select(onLine => string.Join(" / ", onLine))))
                                    .Select(text => (text, ratio: GetRatio(text)))
                                    .MaxBy(x => x.ratio);

                                DrawOnItemLabel(ratio, text, backgroundColor, textColor);
                            }
                            else if (Settings.UniqueIdentificationSettings.ShowWarningTextForUnknownUniques)
                            {
                                const string text = "CHECK ID";
                                var ratio = GetRatio(text);
                                DrawOnItemLabel(ratio, text, Color.Black, Color.Gold);
                            }
                        }
                    }
                    break;
                }
                case GroundItemProcessingType.HeistReward:
                {
                    if (Settings.GroundItemSettings.PriceHeistRewards && !leftPanelRect.Contains(box.TopRight) && !rightPanelRect.Contains(box.TopRight))
                    {
                        if (item.PriceData.MinChaosValue > 0)
                        {
                            var s = FormatPriceRange(item.PriceData);

                            using (Graphics.SetTextScale(Settings.GroundItemSettings.GroundPriceTextScale))
                            {
                                var textSize = Graphics.MeasureText(s);
                                var textPos = new Vector2(box.Right - textSize.X, box.Top);
                                Graphics.DrawBox(textPos, textPos + textSize, Settings.GroundItemSettings.GroundPriceBackgroundColor);
                                Graphics.DrawText(s, textPos, GetFallbackPriceColor(item.PriceData, Settings.VisualPriceSettings.FontColor));
                            }
                        }
                    }

                    break;
                }
            }
        }
    }

    private bool TryGetArtifactPrice(CustomItem item, out double amount, out string artifactName)
    {
        amount = 0;
        artifactName = null;
        if (item?.Element == null)
            return false;

        Element GetElementByString(Element element, string str, int maxDepth)
        {
            if (element == null || string.IsNullOrWhiteSpace(str) || !element.IsValid)
                return null;

            if (element.Text?.Trim() == str)
                return element;

            if (maxDepth <= 0)
                return null;

            return element.Children.Select(c => GetElementByString(c, str, maxDepth - 1)).FirstOrDefault(e => e != null);
        }

        var costElement = GetElementByString(item.Element?.AsObject<HoverItemIcon>()?.Tooltip, "Cost:", 15);
        if (costElement?.Parent == null || 
            costElement.Parent.ChildCount < 2 ||
            costElement.Parent.GetChildAtIndex(1).ChildCount < 3)
            return false;
        var amountText = costElement.Parent.GetChildFromIndices(1, 0)?.Text;
        if (amountText == null)
            return false;
        artifactName = costElement.Parent.GetChildFromIndices(1, 2)?.Text;
        if (artifactName == null)
            return false;
        if (costElement.Text.Equals("Cost:")) // Tujen haggling
        {
            if (!int.TryParse(amountText.TrimEnd('x').Replace(".", null), NumberStyles.Integer, CultureInfo.InvariantCulture, out var amountInt))
            {
                return false;
            }

            amount = amountInt;
            return true;
        }

        if (costElement.Text.Equals("Cost Per Unit:")) // Artifact stacks (Dannig)
        {
            if (!double.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out var costPerUnit))
            {
                return false;
            }

            amount = item.CurrencyInfo.StackSize * costPerUnit;
            return true;
        }

        return false;
    }
}

internal record ItemOnGround(CustomItem Item, GroundItemProcessingType Type, RectangleF? ClientRect, uint WorldItemId = 0);
