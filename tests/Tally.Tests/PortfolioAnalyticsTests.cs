using Tally.Core.Domain;
using Tally.Core.Models;

namespace Tally.Tests;

public sealed class PortfolioAnalyticsTests
{
    #region PositionAnalytics & XIRR

    [Fact]
    public void PositionAnalytics_ComputesAverageCost_Unrealized_Realized_Fees_And_ClosedPositions()
    {
        var secOpen = new Security { Id = "s1", Ticker = "VWCE.DE", Label = "All-World" };
        var secClosed = new Security { Id = "s2", Ticker = "AAPL", Label = "Apple" };

        var trades = new List<SecurityTransaction>
        {
            // Open position: buy 10 @ $100 ($10 fee) -> cost $1010; buy 10 @ $120 ($10 fee) -> cost $1210; total 20 units, $2220 ($111 avg)
            new() { Id = "t1", Date = "2025-01-10", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 100_0000, Fees = 10_0000 },
            new() { Id = "t2", Date = "2025-06-10", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 120_0000, Fees = 10_0000 },
            // Partial sell 5 @ $140 ($5 fee) -> proceeds $695, cost removed = 5/20 * $2220 = $555 -> realized +$140, remaining cost $1665 (15 units @ $111)
            new() { Id = "t3", Date = "2025-10-10", Type = SecurityTransactionType.Sell, SecurityId = "s1", Units = 5_0000, PricePerUnit = 140_0000, Fees = 5_0000 },

            // Closed position: buy 10 @ $200 ($5 fee) -> $2005; sell 10 @ $250 ($5 fee) -> $2495 -> realized +$490
            new() { Id = "t4", Date = "2025-02-01", Type = SecurityTransactionType.Buy, SecurityId = "s2", Units = 10_0000, PricePerUnit = 200_0000, Fees = 5_0000 },
            new() { Id = "t5", Date = "2025-08-01", Type = SecurityTransactionType.Sell, SecurityId = "s2", Units = 10_0000, PricePerUnit = 250_0000, Fees = 5_0000 },
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "s1", Date = "2026-01-09", Price = 148_0000 },
            new() { SecurityId = "s1", Date = "2026-01-10", Price = 150_0000 },
        };

        var res = PositionAnalytics.Compute(
            [secOpen, secClosed],
            trades,
            [],
            dailyPrices,
            [],
            today: new DateOnly(2026, 1, 10));

        var open = Assert.Single(res.ActivePositions);
        Assert.Equal("VWCE.DE", open.Ticker);
        Assert.Equal(15_0000L, open.Units);
        Assert.Equal(166_500L, open.CostBasisCents);
        Assert.Equal(111_0000L, open.AvgCostPrice);
        Assert.Equal(225_000L, open.CurrentValueCents);
        Assert.Equal(58_500L, open.UnrealizedGainCents);
        Assert.Equal(14_000L, open.RealizedGainCents);
        Assert.Equal(2_500L, open.TotalFeesCents);
        Assert.Equal(3_000L, open.DayChangeCents);

        var closed = Assert.Single(res.ClosedPositions);
        Assert.Equal("AAPL", closed.Ticker);
        Assert.Equal(200_500L, closed.TotalBoughtCents);
        Assert.Equal(249_500L, closed.TotalSoldCents);
        Assert.Equal(49_000L, closed.RealizedGainCents);
        Assert.Equal(1_000L, closed.TotalFeesCents);

        long netInvested = 101_000 + 121_000 - 69_500 + 200_500 - 249_500;
        Assert.Equal(res.TotalCurrentValueCents - netInvested, res.TotalUnrealizedGainCents + res.TotalRealizedGainCents);
        Assert.Equal(3_500L, res.TotalFeesCents);
        Assert.True(res.Xirr.HasValue && res.Xirr.Value > 0.30);
    }

    [Fact]
    public void Xirr_ExactOneYearTenPercentReturn_MatchesTenPercent()
    {
        var flows = new List<(DateOnly Date, double Amount)>
        {
            (new DateOnly(2025, 1, 1), -1000.0),
            (new DateOnly(2026, 1, 1), 1100.0)
        };

        var xirr = PositionAnalytics.ComputeXirr(flows);
        Assert.NotNull(xirr);
        Assert.InRange(xirr.Value, 0.0999, 0.1001);
    }

    [Fact]
    public void Xirr_TooShortHorizon_ReturnsNull()
    {
        var flows = new List<(DateOnly Date, double Amount)>
        {
            (new DateOnly(2026, 1, 1), -1000.0),
            (new DateOnly(2026, 1, 5), 1020.0)
        };

        Assert.Null(PositionAnalytics.ComputeXirr(flows));
    }

    #endregion

    #region DailyPortfolioPerformance

    [Fact]
    public void DailyPortfolioPerformance_ComputesDailyTwr_Drawdown_And_WeeklyDownsampling()
    {
        var sec = new Security { Id = "s1", Ticker = "ETF" };
        var trades = new List<SecurityTransaction>
        {
            new() { Id = "t1", Date = "2025-01-02", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 100_0000, Fees = 0 }
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "s1", Date = "2025-01-02", Price = 100_0000 },
            new() { SecurityId = "s1", Date = "2025-01-03", Price = 120_0000 },
            new() { SecurityId = "s1", Date = "2025-01-10", Price = 90_0000 },
            new() { SecurityId = "s1", Date = "2025-01-17", Price = 126_0000 },
        };

        var result = DailyPortfolioPerformance.Compute(
            [sec],
            trades,
            dailyPrices,
            [],
            today: new DateOnly(2025, 1, 20));

        Assert.True(result.HasDailyData);
        Assert.Equal(4, result.DailyPoints.Count);
        Assert.InRange(result.DailyPoints[^1].Twr, 0.259, 0.261);
        Assert.InRange(result.MaxDrawdown, -0.251, -0.249);
        Assert.Equal("2025-01-03", result.MaxDrawdownPeakDate);
        Assert.Equal("2025-01-10", result.MaxDrawdownTroughDate);
        Assert.Equal("2025-01-17", result.MaxDrawdownRecoveryDate);
        Assert.Equal(3, result.WeeklyPoints.Count);
    }

    [Fact]
    public void DailyPortfolioPerformance_FullLiquidationAndReentryIntoNewEtfs_PreservesTwrContinuity()
    {
        var oldEtf = new Security { Id = "old", Ticker = "OLD.DE" };
        var newEtf = new Security { Id = "new", Ticker = "NEW.DE" };

        var trades = new List<SecurityTransaction>
        {
            new() { Id = "t1", Date = "2024-01-02", Type = SecurityTransactionType.Buy, SecurityId = "old", Units = 100_0000, PricePerUnit = 100_0000, Fees = 0 },
            new() { Id = "t2", Date = "2024-12-29", Type = SecurityTransactionType.Sell, SecurityId = "old", Units = 100_0000, PricePerUnit = 200_0000, Fees = 0 },
            new() { Id = "t3", Date = "2025-01-02", Type = SecurityTransactionType.Buy, SecurityId = "new", Units = 180_0000, PricePerUnit = 100_0000, Fees = 0 }
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "old", Date = "2024-01-02", Price = 100_0000 },
            new() { SecurityId = "old", Date = "2024-06-15", Price = 150_0000 },
            new() { SecurityId = "old", Date = "2024-12-27", Price = 200_0000 },
            new() { SecurityId = "old", Date = "2024-12-29", Price = 200_0000 },
            new() { SecurityId = "new", Date = "2024-12-30", Price = 99_0000 },
            new() { SecurityId = "new", Date = "2025-01-02", Price = 100_0000 },
            new() { SecurityId = "new", Date = "2025-06-01", Price = 110_0000 }
        };

        var result = DailyPortfolioPerformance.Compute(
            [oldEtf, newEtf],
            trades,
            dailyPrices,
            [],
            today: new DateOnly(2025, 6, 15));

        Assert.True(result.HasDailyData);
        Assert.InRange(result.DailyPoints[^1].Twr, 1.199, 1.201);
        Assert.InRange(result.MaxDrawdown, -0.001, 0.0);
    }

    #endregion

    #region SecurityPerformance, Risk & Chart Ticks

    [Fact]
    public void SecurityRiskAnalytics_ComputesVolatility_Drawdown_And_Correlation()
    {
        var dates = Enumerable.Range(0, 20).Select(i => new DateOnly(2025, 1, 1).AddDays(i).ToString("yyyy-MM-dd")).ToList();
        var sA = new List<PerformancePoint>();
        var sB = new List<PerformancePoint>();
        var sInv = new List<PerformancePoint>();

        double valA = 1.0, valB = 1.0, valInv = 1.0;
        for (int i = 0; i < dates.Count; i++)
        {
            double step = (i % 2 == 0) ? 0.02 : -0.01;
            if (i > 0)
            {
                valA *= (1.0 + step);
                valB *= (1.0 + step * 1.5);
                valInv *= (1.0 - step);
            }
            sA.Add(new PerformancePoint(dates[i], valA - 1.0));
            sB.Add(new PerformancePoint(dates[i], valB - 1.0));
            sInv.Add(new PerformancePoint(dates[i], valInv - 1.0));
        }

        var riskA = SecurityRiskAnalytics.ComputeFromNormalizedSeries("a", "A", sA);
        Assert.NotNull(riskA.AnnualizedVolatility);
        Assert.True(riskA.AnnualizedVolatility > 0);
        Assert.NotNull(riskA.MaxDrawdown);
        Assert.True(riskA.MaxDrawdown < 0);

        var corr = SecurityRiskAnalytics.ComputeCorrelationMatrix([("A", sA), ("B", sB), ("INV", sInv)]);
        Assert.InRange(corr.Matrix[0, 1]!.Value, 0.99, 1.0);
        Assert.InRange(corr.Matrix[0, 2]!.Value, -1.0, -0.99);
    }

    [Fact]
    public void SecurityPerformance_1M_UsesHourlyIntradayWhenAvailable_AndFallsBackToDailyWhenSparse()
    {
        var today = new DateOnly(2026, 6, 30);
        var daily = new List<SecurityPerformancePrice>();
        for (int d = 0; d <= 40; d++)
        {
            var dt = new DateOnly(2026, 5, 21).AddDays(d);
            daily.Add(new SecurityPerformancePrice { SecurityId = "s1", Date = dt.ToString("yyyy-MM-dd"), Price = 100_0000 + d * 2500 });
        }

        var fiveDayIntraday = new List<SecurityPerformanceIntradayPrice>();
        for (int d = 25; d <= 29; d++)
        {
            for (int h = 9; h <= 16; h++)
            {
                var ts = new DateTimeOffset(2026, 6, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                fiveDayIntraday.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts, Price = 110_0000 });
            }
        }

        var fallback1M = SecurityPerformance.ComputeSeriesForPeriod("1M", daily, fiveDayIntraday, null, today);
        Assert.DoesNotContain(fallback1M, p => p.Label.Contains('T'));

        var fullHourly = new List<SecurityPerformanceIntradayPrice>();
        for (int d = 1; d <= 30; d++)
        {
            for (int h = 9; h <= 15; h++)
            {
                var ts = new DateTimeOffset(2026, 6, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                fullHourly.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts, Price = 102_0000 + d * 2000 + h * 100 });
                if (d >= 29)
                {
                    fullHourly.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts + 300, Price = 102_0000 + d * 2000 + h * 100 + 50 });
                }
            }
        }

        var hourly1M = SecurityPerformance.ComputeSeriesForPeriod("1M", daily, fullHourly, null, today);
        Assert.Equal(30 * 7 + 1, hourly1M.Count);
        Assert.All(hourly1M, p => Assert.Contains('T', p.Label));
    }

    [Fact]
    public void ComputeDailyDateTickLabels_MatchesMonthlyStepOnMultiYearTimeline()
    {
        var dates = new List<string>();
        var start = new DateOnly(2018, 1, 2);
        var end = new DateOnly(2026, 12, 24);
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            dates.Add(d.ToString("yyyy-MM-dd"));
        }

        var labels = ChartTickCalculator.ComputeDailyDateTickLabels(dates);
        var nonEmpty = labels.Where(l => !string.IsNullOrEmpty(l)).ToList();

        Assert.Contains("Jan", nonEmpty);
        Assert.Contains("Apr", nonEmpty);
        Assert.Contains("Jul", nonEmpty);
        Assert.Contains("Oct", nonEmpty);
        Assert.Equal(36, nonEmpty.Count);
    }

    #endregion
}
