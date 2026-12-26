using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record PortfolioCoverageResult(
    bool HasExpenseData,
    int TrailingMonthsUsed,
    long TrailingAnnualExpensesCents,
    long TrailingMonthlyAvgExpensesCents,
    long TrailingAnnualFixedCents,
    long TrailingMonthlyFixedCents,
    double? YearsOfExpensesInvested,
    double? YearsOfFixedExpensesInvested,
    long TotalBankingNetCashflowCents,
    long TotalPortfolioContributionsCents,
    double? OverallSavingsDeployedPct,
    IReadOnlyDictionary<int, double?> DeploymentByYear)
{
    public long ComputeSwrMonthlyCents(long portfolioValueCents, double swrRate) =>
        (long)Math.Round(portfolioValueCents * swrRate / 12.0, MidpointRounding.AwayFromZero);

    public double? ComputeSwrExpenseCoveragePct(long portfolioValueCents, double swrRate) =>
        TrailingMonthlyAvgExpensesCents > 0
            ? (portfolioValueCents * swrRate / 12.0) / TrailingMonthlyAvgExpensesCents
            : null;

    public double? ComputeSwrFixedCoveragePct(long portfolioValueCents, double swrRate) =>
        TrailingMonthlyFixedCents > 0
            ? (portfolioValueCents * swrRate / 12.0) / TrailingMonthlyFixedCents
            : null;
}

public static class PortfolioCoverageAnalytics
{
    public static PortfolioCoverageResult Compute(
        long currentPortfolioValueCents,
        IReadOnlyList<YearlyPortfolioSummaryRow> yearlyPortfolioSummary,
        IEnumerable<Transaction> bankTransactions,
        IEnumerable<Category> categories)
    {
        var txns = bankTransactions as IReadOnlyList<Transaction> ?? bankTransactions.ToList();
        var cats = categories as IReadOnlyList<Category> ?? categories.ToList();

        var monthly = PivotTableCalculator.ComputeMonthlyPivotTable(txns, cats);
        var yearly = PivotTableCalculator.ComputeYearlyPivotTable(txns, cats);

        // Use trailing up-to-12 months for current spending pace (annualized if fewer than 12 months exist)
        var trailing = monthly.Count > 12 ? monthly.GetRange(monthly.Count - 12, 12) : monthly;
        int monthsUsed = trailing.Count;

        long trailingExpensesSum = 0;
        long trailingFixedSum = 0;
        foreach (var m in trailing)
        {
            // Negate signed expense sums so refunds reduce expenses (never Math.Abs per item)
            long monthExp = -(m.FixedCents + m.CyclicalCents + m.IrregularCents);
            long monthFixed = -m.FixedCents;
            if (monthExp > 0) trailingExpensesSum += monthExp;
            if (monthFixed > 0) trailingFixedSum += monthFixed;
        }

        bool hasExpenseData = monthsUsed > 0 && trailingExpensesSum > 0;
        long trailingMonthlyAvg = monthsUsed > 0
            ? (long)Math.Round(trailingExpensesSum / (double)monthsUsed, MidpointRounding.AwayFromZero)
            : 0L;
        long trailingAnnual = monthsUsed > 0
            ? (long)Math.Round((trailingExpensesSum / (double)monthsUsed) * 12.0, MidpointRounding.AwayFromZero)
            : 0L;

        long trailingMonthlyFixed = monthsUsed > 0
            ? (long)Math.Round(trailingFixedSum / (double)monthsUsed, MidpointRounding.AwayFromZero)
            : 0L;
        long trailingAnnualFixed = monthsUsed > 0
            ? (long)Math.Round((trailingFixedSum / (double)monthsUsed) * 12.0, MidpointRounding.AwayFromZero)
            : 0L;

        double? yearsInvested = trailingAnnual > 0
            ? (double)currentPortfolioValueCents / trailingAnnual
            : null;
        double? yearsFixedInvested = trailingAnnualFixed > 0
            ? (double)currentPortfolioValueCents / trailingAnnualFixed
            : null;

        // Yearly Savings Deployment: compare each year's Portfolio Contributions against Banking Net Cashflow
        var cashflowByYear = new Dictionary<int, long>();
        foreach (var y in yearly)
        {
            if (int.TryParse(y.Year, out int yr))
            {
                cashflowByYear[yr] = y.TotalCents;
            }
        }

        var deploymentByYear = new Dictionary<int, double?>();
        long overlapNetCashflow = 0;
        long overlapContributions = 0;

        foreach (var row in yearlyPortfolioSummary)
        {
            if (cashflowByYear.TryGetValue(row.Year, out var netCf))
            {
                if (netCf > 0)
                {
                    deploymentByYear[row.Year] = (double)row.ContributionsCents / netCf;
                    overlapNetCashflow += netCf;
                    overlapContributions += row.ContributionsCents;
                }
                else
                {
                    deploymentByYear[row.Year] = null;
                }
            }
            else
            {
                deploymentByYear[row.Year] = null;
            }
        }

        double? overallDeployment = overlapNetCashflow > 0
            ? (double)overlapContributions / overlapNetCashflow
            : null;

        return new PortfolioCoverageResult(
            hasExpenseData,
            monthsUsed,
            trailingAnnual,
            trailingMonthlyAvg,
            trailingAnnualFixed,
            trailingMonthlyFixed,
            yearsInvested,
            yearsFixedInvested,
            overlapNetCashflow,
            overlapContributions,
            overallDeployment,
            deploymentByYear);
    }
}
