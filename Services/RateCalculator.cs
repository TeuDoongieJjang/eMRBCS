using eMRBCS.Models;

namespace eMRBCS.Services
{
    public sealed record CommodityLine(string Label, int From, int To, decimal Quantity, decimal Rate, decimal Amount, bool IsMinimum);

    public static class RateCalculator
    {
        // Fixed tiers: Minimum 0-10, 11-20, 21-30, 31-40, 41-50, 51-up  (6 tiers)
        private const int TierCount = 6;

        /// rates = Billing_rates rows of ONE consumer type + meter size, ordered by bill_id.
        /// If the table has fewer than 6 rows, the missing tiers reuse the LAST row's rate
        /// (e.g. a 5-row table: 41-up rate is used for both 41-50 and 51-up).
        /// Labels show the usage range actually billed and the quantity in brackets:
        ///   "Minimum 0 - 10 (10)", "11 - 20 (10)", ..., "51 - 100 (50)"
        public static List<CommodityLine> Breakdown(IList<Billing_rates>? rates, float usage, int minUsage = 0, int tierSize = 10)
        {
            var lines = new List<CommodityLine>();
            if (rates == null || rates.Count == 0) return lines;
            if (tierSize <= 0) tierSize = 10;

            decimal RateOf(int tier) => (decimal)rates[Math.Min(tier, rates.Count - 1)].brate;

            int remaining = Math.Max(0, (int)usage - Math.Max(0, minUsage));

            // tier 0: minimum, always billed
            decimal minRate = RateOf(0);
            lines.Add(new CommodityLine($"Minimum 0 - {tierSize} ({tierSize})", 0, tierSize, tierSize, minRate, minRate, true));

            int covered = tierSize;
            remaining = Math.Max(0, remaining - tierSize);

            for (int tier = 1; tier < TierCount && remaining > 0; tier++)
            {
                bool isLast = tier == TierCount - 1;                  // 51-up takes everything left
                int take = isLast ? remaining : Math.Min(remaining, tierSize);
                decimal rate = RateOf(tier);

                int from = covered + 1;
                int to = covered + take;

                lines.Add(new CommodityLine($"{from} - {to} ({take})", from, to, take, rate, take * rate, false));

                covered += take;
                remaining -= take;
            }
            return lines;
        }
    }
}