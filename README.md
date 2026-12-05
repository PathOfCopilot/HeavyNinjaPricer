# NinjaPricer
ExileCore2 Plugin for instant price checking. Originally made by https://github.com/DetectiveSquirrel/

What does it do?
This plugin downloads public price data.
The data can then be used to price check items such as:
- Currency
- Divination Cards
- Essences
- Fragments
- Uniques

The plugin can also show the overall worth of a stash tab or inventory.

Item that aren't available in the data show 0c as price.
Item that have multiple variants show a range between the lowest and highest cost. The plugin can't differentiate between them.

## Named drop sounds

On startup and when reloading the sound list, NinjaPricer restores missing WAV files from the plugin assembly into `config/NinjaPricer/CurrencySounds` and `config/NinjaPricer/UniqueSounds`. You can replace or add files in those folders and their subfolders. A WAV for a unique in the main configuration folder takes precedence over the included version.

Currency, precursor tablets, and Expedition Logbooks select a WAV by their base names. Unique drops use their identified name or the sole possible name from their item art. The included 30 uniques were selected using the Forbidden Rites market.

All alerts share the existing volume and Exalted Orb threshold and require a positive price from the selected market. Tablet prices are matched by rarity, and Expedition Logbook uses the market's single quote. **Play Currency Sounds** controls the included named sound packs. A matching WAV replaces the default alert. Enable **Play Default Sound With Currency Sounds** to also hear the default sound on a priced drop without a matching WAV. A named alert plays once per ground drop.
