using eMRBCS.Models;
using System.Globalization;

namespace eMRBCS.Services
{
    public sealed record CommodityLine(string Label, decimal From, decimal To, decimal Quantity, decimal Rate, decimal Amount, bool IsMinimum);

    public static class RateCalculator
    {
        // Tiers: Minimum 0-10 | 11-20 | 21-30 | 31-40 | 41-50 | 51-consumption  (6 tiers)
        private const int TierCount = 6;

        private static string Fmt(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        public static List<CommodityLine> Breakdown(IList<Billing_rates>? rates, float usage, int tierSize = 10)
        {
            var lines = new List<CommodityLine>();
            if (rates == null || rates.Count == 0) return lines;
            if (tierSize <= 0) tierSize = 10;

            decimal RateOf(int tier) => (decimal)rates[Math.Min(tier, rates.Count - 1)].brate;

            decimal total = (decimal)Math.Max(0f, usage);   // FULL consumption, nothing subtracted
            decimal size = tierSize;

            // Tier 0: minimum, always billed (flat amount)
            decimal minQty = Math.Min(total, size);
            decimal minRate = RateOf(0);
            lines.Add(new CommodityLine($"Minimum 0 - {tierSize} ({Fmt(minQty)})",
                                        0, size, minQty, minRate, minRate, true));

            decimal covered = size;

            for (int tier = 1; tier < TierCount && total > covered; tier++)
            {
                bool isLast = tier == TierCount - 1;                       // 51 - consumption
                decimal upper = isLast ? total : Math.Min(total, covered + size);
                decimal take = upper - covered;
                decimal rate = RateOf(tier);

                lines.Add(new CommodityLine($"{Fmt(covered + 1)} - {Fmt(upper)} ({Fmt(take)})",
                                            covered + 1, upper, take, rate, take * rate, false));
                covered = upper;
            }
            return lines;
        }
    }
}