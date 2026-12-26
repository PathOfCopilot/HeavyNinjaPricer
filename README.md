# Heavy Ninja Pricer

Heavy Ninja Pricer is a customized build of [NinjaPricer](https://github.com/exCore2/NinjaPricer) for Path of Exile 2 and ExileCore2 on .NET 10. The original plugin was created by [DetectiveSquirrel](https://github.com/DetectiveSquirrel).

What does it do?
This plugin downloads public price data.
The data can then be used to price check items such as:
- Currency
- Divination Cards
- Essences
- Fragments
- Uniques

The plugin can also show the overall worth of a stash tab or inventory.

## Unique items

Reward panels can call `NinjaPrice.GetUniqueQuote` through PluginBridge as `Func<Entity, (double MinEx, double MaxEx)?>`. It returns the active market's price range in Exalted Orbs, including known zero prices. A single price has two equal endpoints. A missing quote or a non-unique item returns `null`. Ground alert thresholds do not apply.

Unidentified drops use the game art catalog, a local backup when available and the bundled catalog. If a new icon is missing, the plugin also checks the item art and exact base in the current market data. It retries when a ground label arrives before its icon. This lookup uses data already downloaded by the plugin.

Prices match both the unique name and the exact base, including Runemastered and Runeforged variants. Shared art can still give several candidates. The range covers the candidates with quotes. Check individual rolls on Trade before selling.

### Optional roll comparisons and ground alerts

The local file `config/NinjaPricer/UniqueRollPrices.json` can set a minimum in Chaos and provide dated asking prices for specific rolls. The plugin reads it on startup and when you reload prices. Omit the file to keep the default behaviour.

```json
{
  "League": "Example league",
  "MinimumChaos": 2,
  "ShowUnpriced": true,
  "ShowAllKnownUniquePrices": false,
  "AlwaysShowBaseTypes": [],
  "PriceBelowMinimumBaseTypes": [],
  "ConfirmedAlertsChaos": { "Wide Belt": 50 },
  "Samples": [
    {
      "Name": "Example item",
      "BaseType": "Example base",
      "Condition": "Both bonuses at 30%",
      "Chaos": 12,
      "Sellers": 4,
      "CheckedUtc": "2026-01-01T10:00:00Z"
    }
  ]
}
```

Use the lowest comparable asking price from at least three different sellers. A label such as `0.3-12R` compares the regular quote with the starting ask for those rolls. Hover for the condition and date. The item still needs identification to check its rolls. The reference leaves stash totals and sound valuations unchanged. It expires after 48 hours. Refresh samples manually. The plugin makes no Trade requests.

The minimum applies to the plugin's ground labels and sounds only in the specified league. Unique tablets always bypass this minimum, including unidentified tablets and those without a price. The optional `AlwaysShowBaseTypes` array also exempts all uniques on the listed bases, including unidentified items. Use exact base names, such as `"Sanctuary Sword"`. These exceptions leave prices unchanged.

Set `ShowAllKnownUniquePrices` to `true` to show a price next to each visible unique with a market quote, including zero and small fractions. Missing quotes stay blank. With ground pricing enabled this bypasses both price display thresholds in the configured league. The game still controls label visibility, including items revealed with **Alt**. The setting does not lower alert thresholds.

With the default setting, hold **Alt** to see prices below `MinimumChaos` on visible unique ground labels. Release Alt to restore the usual minimum. To keep prices visible for a shared base such as `"Pearl Ring"` even without Alt, add its exact name to `PriceBelowMinimumBaseTypes`. Both options show the price in the normal font colour. Sound alerts, unique name overlays and the plugin bridge still use the minimum. The ground price settings still apply.

The optional `ConfirmedAlertsChaos` object sets a separate alert threshold in Chaos for each listed base. The example gives a unique Wide Belt a red and white frame and a short beam above its label only when the identified name or artwork points to one unique and the lowest current league quote reaches 50 Chaos. An ambiguous image, a league fallback, and a high roll estimate cannot trigger the effect. The same check gates the usual sounds, including while a panel is open. The ordinary minimum and sound settings still apply.

Keep a plain visible label for these bases in your game filter and remove any unconditional beam or sound from that rule. The overlay needs a visible label and cannot turn off effects the game has already drawn. Omit `ConfirmedAlertsChaos` to keep the usual highlights.

For other uniques, a quote or current roll reference must meet or exceed the minimum after rounding to two decimal places. A minimum of 2 includes items worth exactly 2 Chaos Orbs. Zero disables the minimum. Other plugins can call `NinjaPrice.ShowUniqueDrop` with an item entity to check this rule. The game itself controls its own loot labels.

With unknown-item warnings enabled, **CHECK ID** marks unresolved art. A missing market quote is flagged on hover. Unpriced items do not contribute to the stash total or trigger price-based alerts.

## Named drop sounds

On startup and when reloading the sound list, NinjaPricer restores missing WAV files from the plugin assembly into `config/NinjaPricer/CurrencySounds` and `config/NinjaPricer/UniqueSounds`. You can replace or add files in those folders and their subfolders. A WAV for a unique in the main configuration folder takes precedence over the included version.

Currency sounds use short English folders such as `Currency`, `Runes`, `Tablets`, and `Ritual`. NinjaPricer moves the older folders to these names before restoring any missing sounds. If two files have the same destination, the file already at the destination stays active and the other is kept in `config/NinjaPricer/SoundConflicts`.

Currency, precursor tablets, and Expedition Logbooks select a WAV by their base names. Unique drops use their identified name or the sole possible name from their item art. The included 30 uniques were selected using the Forbidden Rites market.

Prices follow the active character automatically. League characters use their own league's market for prices and alerts. SSF characters use the corresponding trade market as a reference. On Standard, a missing ground quote can use the current trade league's quote, marked `[L]`.

All drop sounds share **Sound Notification Settings → Value Threshold**. With **Visual Price Settings → Show Prices In Chaos** on, a threshold of 10 means 10 Chaos Orbs. Turn it off and the same setting means 10 Exalted Orbs. For a price range, the upper end counts. Chaos alerts use the exchange rate from the quote's market, including `[L]` quotes. Drops stay silent without a positive price or a required exchange rate.

Tablet prices are matched by rarity, and Expedition Logbook uses the market's single quote. **Play Currency Sounds** controls the included named sound packs. A matching WAV replaces the default alert. Enable **Play Default Sound With Currency Sounds** to also hear the default sound on a priced drop without a matching WAV. A named alert plays once per ground drop. The plugin remembers the last 4,096 named drops by map instance and ground entity, including across area refreshes and portal trips. Two separate drops of the same item still trigger two alerts.

### Drop alert playback

Drop alerts play in the order NinjaPricer detects them. Each WAV finishes before the next starts. The sound notification volume applies to the file queued for playback. Turning off notifications clears the pending alerts, and an alert already playing can finish.
