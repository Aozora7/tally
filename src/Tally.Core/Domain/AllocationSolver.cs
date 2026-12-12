using System.Globalization;

namespace Tally.Core.Domain;

public sealed record AllocationSolveResult(
    bool Success,
    IReadOnlyDictionary<string, double> Targets,
    string? Error);

public sealed record HoldingSnapshot(string Ticker, long ValueCents);

public sealed record RebalanceDeviationRow(
    string Ticker,
    long NewValueCents,
    double NewPercent,
    double TargetPercent,
    double Deviation);

public sealed record RebalanceRecommendation(
    string Ticker,
    bool IsBuy,
    long AmountCents,
    IReadOnlyList<RebalanceDeviationRow> ResultingAllocations,
    double TotalDeviation);

public static class AllocationSolver
{
    private const double PivotTolerance = 1e-12;
    private const double InconsistencyTolerance = 1e-10;
    private const double SumTolerance = 1e-6;

    public static AllocationSolveResult Solve(
        IEnumerable<string> ruleLines,
        IEnumerable<string> knownTickers)
    {
        var knownSet = knownTickers.ToHashSet(StringComparer.Ordinal);
        var nonBlankLines = ruleLines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (nonBlankLines.Count == 0)
        {
            return new AllocationSolveResult(false, new Dictionary<string, double>(), "Add at least one allocation rule.");
        }

        var parsedEquations = new List<LinearExpr>(nonBlankLines.Count);
        var referencedTickers = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < nonBlankLines.Count; i++)
        {
            var line = nonBlankLines[i];
            var eqParts = line.Split('=');
            if (eqParts.Length != 2)
            {
                return Fail($"Rule {i + 1}: Equation must contain exactly one '='.");
            }

            try
            {
                var lhs = ParseExpression(Tokenize(eqParts[0]));
                var rhs = ParseExpression(Tokenize(eqParts[1]));
                var diff = lhs.Subtract(rhs);

                foreach (var ident in diff.Coefficients.Keys)
                {
                    if (ident == "Total") continue;
                    if (!knownSet.Contains(ident))
                    {
                        return Fail($"Rule {i + 1}: Unknown ticker '{ident}'.");
                    }
                    referencedTickers.Add(ident);
                }

                parsedEquations.Add(diff);
            }
            catch (FormatException ex)
            {
                return Fail($"Rule {i + 1}: {ex.Message}");
            }
        }

        if (referencedTickers.Count == 0)
        {
            return Fail("Equations must reference at least one known ticker.");
        }

        var tickers = referencedTickers.OrderBy(t => t, StringComparer.Ordinal).ToList();
        int n = tickers.Count;
        var tickerIndex = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (int i = 0; i < n; i++) tickerIndex[tickers[i]] = i;

        // Build augmented matrix (m rows x (n + 1) cols): sum(c_j * x_j) = rhs
        int m = parsedEquations.Count + 1; // +1 for normalization sum(x_j) = 1
        var matrix = new double[m, n + 1];

        for (int r = 0; r < parsedEquations.Count; r++)
        {
            var eq = parsedEquations[r];
            double totalCoeff = eq.Coefficients.TryGetValue("Total", out var tc) ? tc : 0.0;

            for (int c = 0; c < n; c++)
            {
                double coeff = eq.Coefficients.TryGetValue(tickers[c], out var vc) ? vc : 0.0;
                matrix[r, c] = coeff + totalCoeff;
            }
            // diff = sum(a_i * x_i) + constant = 0 => sum(a_i * x_i) = -constant
            matrix[r, n] = -eq.Constant;
        }

        // Normalization equation: sum(x_j) = 1
        for (int c = 0; c < n; c++) matrix[m - 1, c] = 1.0;
        matrix[m - 1, n] = 1.0;

        if (m < n)
        {
            return Fail($"Underdetermined system: {n} securities referenced but only {parsedEquations.Count} rule(s) provided.");
        }

        // Gaussian elimination with partial pivoting (RREF)
        int pivotRow = 0;
        for (int col = 0; col < n && pivotRow < m; col++)
        {
            int maxRow = pivotRow;
            double maxVal = Math.Abs(matrix[pivotRow, col]);
            for (int r = pivotRow + 1; r < m; r++)
            {
                double val = Math.Abs(matrix[r, col]);
                if (val > maxVal)
                {
                    maxVal = val;
                    maxRow = r;
                }
            }

            if (maxVal < PivotTolerance) continue;

            if (maxRow != pivotRow)
            {
                for (int c = col; c <= n; c++)
                {
                    (matrix[pivotRow, c], matrix[maxRow, c]) = (matrix[maxRow, c], matrix[pivotRow, c]);
                }
            }

            double pivot = matrix[pivotRow, col];
            for (int c = col; c <= n; c++)
            {
                matrix[pivotRow, c] /= pivot;
            }

            for (int r = 0; r < m; r++)
            {
                if (r == pivotRow) continue;
                double factor = matrix[r, col];
                if (Math.Abs(factor) < PivotTolerance) continue;
                for (int c = col; c <= n; c++)
                {
                    matrix[r, c] -= factor * matrix[pivotRow, c];
                }
            }

            pivotRow++;
        }

        // Check consistency on remaining zero rows
        for (int r = pivotRow; r < m; r++)
        {
            if (Math.Abs(matrix[r, n]) > InconsistencyTolerance)
            {
                return Fail("Allocation rules are inconsistent (no valid solution exists).");
            }
        }

        if (pivotRow < n)
        {
            return Fail("Allocation rules are underdetermined (add more rules to uniquely determine all targets).");
        }

        var targets = new Dictionary<string, double>(n, StringComparer.Ordinal);
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double val = matrix[i, n];
            if (val < -InconsistencyTolerance)
            {
                return Fail($"Rule solution produces negative allocation ({val * 100:0.##}%) for {tickers[i]}.");
            }
            if (val < 0) val = 0;
            targets[tickers[i]] = val;
            sum += val;
        }

        if (Math.Abs(sum - 1.0) > SumTolerance)
        {
            return Fail($"Target allocations do not sum to 100% (got {sum * 100:0.##}%).");
        }

        return new AllocationSolveResult(true, targets, null);
    }

    public static RebalanceRecommendation? ComputeRebalanceRecommendation(
        IReadOnlyList<HoldingSnapshot> currentHoldings,
        IReadOnlyDictionary<string, double> targetAllocations,
        long depositCents)
    {
        if (depositCents == 0 || targetAllocations.Count == 0) return null;

        var holdingMap = currentHoldings.ToDictionary(h => h.Ticker, h => h.ValueCents, StringComparer.Ordinal);
        long currentTotal = currentHoldings.Sum(h => h.ValueCents);
        long newTotal = currentTotal + depositCents;
        if (newTotal <= 0) return null;

        var allTickers = targetAllocations.Keys
            .Union(holdingMap.Keys, StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        string? bestTicker = null;
        double bestSsd = double.PositiveInfinity;
        List<RebalanceDeviationRow>? bestRows = null;

        foreach (var candidate in targetAllocations.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            long candidateCur = holdingMap.TryGetValue(candidate, out var cv) ? cv : 0L;
            if (depositCents < 0 && candidateCur + depositCents < 0)
            {
                continue; // Cannot sell more than held
            }

            double ssd = 0.0;
            var rows = new List<RebalanceDeviationRow>(allTickers.Count);

            foreach (var ticker in allTickers)
            {
                long curVal = holdingMap.TryGetValue(ticker, out var v) ? v : 0L;
                long newVal = ticker == candidate ? curVal + depositCents : curVal;
                double newPct = (double)newVal / newTotal;
                double targetPct = targetAllocations.TryGetValue(ticker, out var tp) ? tp : 0.0;
                double dev = newPct - targetPct;
                ssd += dev * dev;
                rows.Add(new RebalanceDeviationRow(ticker, newVal, newPct, targetPct, dev));
            }

            if (ssd < bestSsd)
            {
                bestSsd = ssd;
                bestTicker = candidate;
                bestRows = rows;
            }
        }

        if (bestTicker is null || bestRows is null) return null;

        double totalAbsDev = bestRows.Sum(r => Math.Abs(r.Deviation));
        return new RebalanceRecommendation(
            bestTicker,
            depositCents > 0,
            Math.Abs(depositCents),
            bestRows,
            totalAbsDev);
    }

    private static AllocationSolveResult Fail(string error) =>
        new(false, new Dictionary<string, double>(), error);

    private enum TokenKind { Number, Ident, Plus, Star, LParen, RParen, End }
    private sealed record Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < input.Length)
        {
            char ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }
            if (ch == '(') { tokens.Add(new Token(TokenKind.LParen, "(")); i++; continue; }
            if (ch == ')') { tokens.Add(new Token(TokenKind.RParen, ")")); i++; continue; }
            if (ch == '+') { tokens.Add(new Token(TokenKind.Plus, "+")); i++; continue; }
            if (ch == '*') { tokens.Add(new Token(TokenKind.Star, "*")); i++; continue; }

            if (char.IsDigit(ch) || ch == '.')
            {
                int start = i;
                while (i < input.Length && (char.IsDigit(input[i]) || input[i] == '.')) i++;
                tokens.Add(new Token(TokenKind.Number, input[start..i]));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                int start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_' || input[i] == '.')) i++;
                tokens.Add(new Token(TokenKind.Ident, input[start..i]));
                continue;
            }

            throw new FormatException($"Unexpected character '{ch}'.");
        }

        tokens.Add(new Token(TokenKind.End, string.Empty));
        return tokens;
    }

    private static LinearExpr ParseExpression(List<Token> tokens)
    {
        int pos = 0;
        var expr = ParseExpr(tokens, ref pos);
        if (tokens[pos].Kind != TokenKind.End)
        {
            throw new FormatException($"Unexpected token '{tokens[pos].Text}'.");
        }
        return expr;
    }

    private static LinearExpr ParseExpr(List<Token> tokens, ref int pos)
    {
        var left = ParseTerm(tokens, ref pos);
        while (tokens[pos].Kind == TokenKind.Plus)
        {
            pos++;
            var right = ParseTerm(tokens, ref pos);
            left = left.Add(right);
        }
        return left;
    }

    private static LinearExpr ParseTerm(List<Token> tokens, ref int pos)
    {
        var left = ParseAtom(tokens, ref pos);
        while (tokens[pos].Kind == TokenKind.Star)
        {
            pos++;
            var right = ParseAtom(tokens, ref pos);
            left = left.Multiply(right);
        }
        return left;
    }

    private static LinearExpr ParseAtom(List<Token> tokens, ref int pos)
    {
        var tok = tokens[pos];
        if (tok.Kind == TokenKind.Number)
        {
            pos++;
            if (!double.TryParse(tok.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                throw new FormatException($"Invalid number '{tok.Text}'.");
            return LinearExpr.FromConstant(num);
        }

        if (tok.Kind == TokenKind.Ident)
        {
            pos++;
            return LinearExpr.FromVariable(tok.Text);
        }

        if (tok.Kind == TokenKind.LParen)
        {
            pos++;
            var inner = ParseExpr(tokens, ref pos);
            if (tokens[pos].Kind != TokenKind.RParen)
                throw new FormatException("Missing closing parenthesis ')'.");
            pos++;
            return inner;
        }

        throw new FormatException($"Unexpected token '{tok.Text}'.");
    }

    private sealed class LinearExpr
    {
        public Dictionary<string, double> Coefficients { get; } = new(StringComparer.Ordinal);
        public double Constant { get; private set; }

        public bool IsScalar => Coefficients.Count == 0;

        public static LinearExpr FromConstant(double val) => new() { Constant = val };

        public static LinearExpr FromVariable(string name)
        {
            var e = new LinearExpr();
            e.Coefficients[name] = 1.0;
            return e;
        }

        public LinearExpr Add(LinearExpr other)
        {
            var res = new LinearExpr { Constant = Constant + other.Constant };
            foreach (var kv in Coefficients) res.Coefficients[kv.Key] = kv.Value;
            foreach (var kv in other.Coefficients)
            {
                res.Coefficients[kv.Key] = res.Coefficients.TryGetValue(kv.Key, out var cur)
                    ? cur + kv.Value
                    : kv.Value;
            }
            return res;
        }

        public LinearExpr Subtract(LinearExpr other)
        {
            var res = new LinearExpr { Constant = Constant - other.Constant };
            foreach (var kv in Coefficients) res.Coefficients[kv.Key] = kv.Value;
            foreach (var kv in other.Coefficients)
            {
                res.Coefficients[kv.Key] = res.Coefficients.TryGetValue(kv.Key, out var cur)
                    ? cur - kv.Value
                    : -kv.Value;
            }
            return res;
        }

        public LinearExpr Multiply(LinearExpr other)
        {
            if (IsScalar) return other.Scale(Constant);
            if (other.IsScalar) return Scale(other.Constant);
            throw new FormatException("Cannot multiply two variables together; equations must be linear.");
        }

        private LinearExpr Scale(double factor)
        {
            var res = new LinearExpr { Constant = Constant * factor };
            foreach (var kv in Coefficients)
            {
                res.Coefficients[kv.Key] = kv.Value * factor;
            }
            return res;
        }
    }
}
