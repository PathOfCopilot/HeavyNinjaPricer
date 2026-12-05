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

## Currency drop sounds

NinjaPricer installs the included named WAV files into `config/NinjaPricer/CurrencySounds` on startup and when reloading the sound list. Missing files are restored from the plugin assembly without an internet connection. Existing WAV files are kept as-is, so you can also add or replace files in this folder and its subfolders. Reload the sound list or restart the overlay. **Play Currency Sounds** under **Sound Notification Settings** can turn these alerts off. The alert uses the displayed world item's base name and the existing alert volume and threshold in Exalted Orbs. Only prices from the selected market count toward this threshold. When a matching currency WAV exists, it replaces the default price alert. When currency sounds are active, the default alert is muted unless **Play Default Sound With Currency Sounds** is enabled. Currency alerts play once per ground drop, so the same label does not replay when it leaves and re-enters view, while a new drop can play its alert.
