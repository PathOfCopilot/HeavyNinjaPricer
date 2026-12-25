using System.Collections.Generic;
using NinjaPricer.Enums;

namespace NinjaPricer;

public partial class NinjaPricer
{
    public class RelevantPriceData // store data that was got from checking the item against the poe.ninja data
    {
        public double MinChaosValue { get; set; }
        public double MaxChaosValue { get; set; }
        public double ChangeInLast7Days { get; set; }
        public ItemTypes ItemType { get; set; }
        public string DetailsId { get; set; }
        public double? FallbackChaosRate { get; set; }
        public string FallbackLeagueTag { get; set; }
        internal bool HasUniqueQuote { get; set; }
        internal RollAsk RollReference { get; set; }

        public override string ToString()
        {
            return $"MinChaosValue: {MinChaosValue}, MaxChaosValue: {MaxChaosValue}, ChangeInLast7Days: {ChangeInLast7Days}, ItemType: {ItemType}, DetailsId: {DetailsId}";
        }
    }
}
