using System.Numerics;
using Sudoku.Core.Models;

namespace Sudoku.Core.Services;

public static class HintFinder
{
    public static SudokuHint? Find(BoardDefinition board, int[] current, int[] solution, SudokuSolver solver)
    {
        var empties = Enumerable.Range(0, board.CellCount)
            .Where(i => current[i] == 0)
            .ToList();
        if (empties.Count == 0)
            return null;

        var wrongCells = Enumerable.Range(0, board.CellCount)
            .Where(i => current[i] != 0 && current[i] != solution[i])
            .ToList();
        if (wrongCells.Count > 0)
            return WrongEntryHint(board, current, solution, wrongCells);

        var candidates = new int[board.CellCount];
        foreach (var cell in empties)
            candidates[cell] = solver.CandidatesMask(current, board, cell);

        var naked = FindNakedSingle(current, candidates);
        if (naked >= 0 && SingleValue(candidates[naked]) == solution[naked])
            return new SudokuHint(naked, SingleValue(candidates[naked]), "naked-single",
                NakedSingleExplanation(board, current, candidates, naked, SingleValue(candidates[naked])));

        var hidden = FindHiddenSingle(board, current, candidates, solution);
        if (hidden is not null)
            return new SudokuHint(hidden.Value.Cell, hidden.Value.Value, "hidden-single",
                HiddenSingleExplanation(board, current, candidates, hidden.Value.Group, hidden.Value.Cell, hidden.Value.Value));

        var advanced = TryAdvanced(board, current, solution, candidates);
        if (advanced is not null)
            return advanced;

        var forcing = TryForcing(board, current, solution, candidates, solver);
        if (forcing is not null)
            return forcing;

        return RevealHint(board, current, solution, candidates);
    }

    private static SudokuHint WrongEntryHint(BoardDefinition board, int[] current, int[] solution, List<int> wrongCells)
    {
        var cell = wrongCells[0];
        var value = solution[cell];
        var reason = DescribeConflict(board, current, cell, current[cell], ignore: -1);
        var text = reason is null
            ? $"Клетка ({CellName(board, cell)}): сейчас в ней стоит {ValueText(current[cell])}, но эта цифра не совпадает с единственным решением. Уберите её, правильная цифра — {ValueText(value)}."
            : $"Клетка ({CellName(board, cell)}): сейчас в ней стоит {ValueText(current[cell])}, и это ошибка — {reason}. Правильная цифра — {ValueText(value)}.";
        return new SudokuHint(cell, value, "correction", text);
    }

    private static int FindNakedSingle(int[] current, int[] candidates)
    {
        for (var cell = 0; cell < current.Length; cell++)
        {
            if (current[cell] != 0)
                continue;
            var mask = candidates[cell];
            if (mask != 0 && (mask & (mask - 1)) == 0)
                return cell;
        }

        return -1;
    }

    private static HiddenSingle? FindHiddenSingle(BoardDefinition board, int[] current, int[] candidates, int[] solution)
    {
        foreach (var group in board.Groups)
        {
            if (group.Length != board.Size)
                continue;

            var used = 0;
            foreach (var cell in group)
            {
                if (current[cell] != 0)
                    used |= 1 << (current[cell] - 1);
            }

            for (var value = 1; value <= board.Size; value++)
            {
                var bit = 1 << (value - 1);
                if ((used & bit) != 0)
                    continue;

                var found = -1;
                var count = 0;
                foreach (var cell in group)
                {
                    if (current[cell] != 0 || (candidates[cell] & bit) == 0)
                        continue;
                    found = cell;
                    if (++count > 1)
                        break;
                }

                if (count == 1 && solution[found] == value)
                    return new HiddenSingle(found, value, group);
            }
        }

        return null;
    }

    private static SudokuHint? TryAdvanced(BoardDefinition board, int[] current, int[] solution, int[] rawCandidates)
    {
        var candidates = (int[])rawCandidates.Clone();
        var steps = new List<string>();
        var techniques = new List<string>();

        for (var iteration = 0; iteration < 40; iteration++)
        {
            var naked = FindNakedSingle(current, candidates);
            if (naked >= 0)
            {
                var value = SingleValue(candidates[naked]);
                if (value != solution[naked])
                    return null;
                var explanation = steps.Count == 0
                    ? NakedSingleExplanation(board, current, candidates, naked, value)
                    : $"{string.Join(" ", steps)} В итоге клетка ({CellName(board, naked)}) сокращается до одного варианта — {ValueText(value)}.";
                var technique = steps.Count == 0 ? "naked-single" : techniques[^1];
                return new SudokuHint(naked, value, technique, explanation);
            }

            var hidden = FindHiddenSingle(board, current, candidates, solution);
            if (hidden is not null)
            {
                var explanation = steps.Count == 0
                    ? HiddenSingleExplanation(board, current, candidates, hidden.Value.Group, hidden.Value.Cell, hidden.Value.Value)
                    : $"{string.Join(" ", steps)} После этого {HiddenSingleExplanation(board, current, candidates, hidden.Value.Group, hidden.Value.Cell, hidden.Value.Value)}";
                var technique = steps.Count == 0 ? "hidden-single" : techniques[^1];
                return new SudokuHint(hidden.Value.Cell, hidden.Value.Value, technique, explanation);
            }

            var applied = ApplyNakedSubset(board, current, candidates)
                ?? ApplyHiddenSubset(board, current, candidates)
                ?? ApplyLockedCandidates(board, current, candidates);
            if (applied is null)
                break;

            steps.Add(applied.Value.Text);
            techniques.Add(applied.Value.Technique);

            if (HasEmptyCandidate(candidates, current))
                return null;
        }

        return null;
    }

    private static SudokuHint? TryForcing(BoardDefinition board, int[] current, int[] solution, int[] candidates, SudokuSolver solver)
    {
        var order = Enumerable.Range(0, board.CellCount)
            .Where(i => current[i] == 0 && candidates[i] != 0)
            .OrderBy(i => BitOperations.PopCount((uint)candidates[i]))
            .ThenBy(i => i)
            .Take(24)
            .ToList();

        foreach (var cell in order)
        {
            var digits = Values(candidates[cell]);
            if (digits.Count < 2)
                continue;

            var proofs = new Dictionary<int, string>();
            var proven = true;
            foreach (var value in digits)
            {
                if (value == solution[cell])
                    continue;
                var proof = ProveContradiction(board, current, cell, value, solver);
                if (proof is null)
                {
                    proven = false;
                    break;
                }

                proofs[value] = proof;
            }

            if (!proven)
                continue;

            var answer = solution[cell];
            if (!digits.Contains(answer))
                continue;

            var parts = proofs
                .OrderBy(p => p.Key)
                .Select(p => $"если поставить {ValueText(p.Key)}, то {p.Value}")
                .ToList();
            var text = $"Клетка ({CellName(board, cell)}): возможны {DigitsText(digits)}. " +
                       "Проверяю варианты: " + string.Join("; ", parts) +
                       $". Значит остаётся только {ValueText(answer)}.";
            return new SudokuHint(cell, answer, "forcing-chain", text);
        }

        return null;
    }

    private static string? ProveContradiction(BoardDefinition board, int[] current, int cell, int value, SudokuSolver solver)
    {
        var probe = (int[])current.Clone();
        probe[cell] = value;

        if (!solver.IsValid(probe, board, allowEmpty: true))
        {
            var conflict = DescribeConflict(board, probe, cell, value, ignore: cell);
            return conflict is null ? "сразу возникает нарушение правил" : $"сразу возникает нарушение правил — {conflict}";
        }

        var propagation = PropagateSingles(board, probe, solver);
        if (propagation.Contradiction)
            return $"возникает противоречие: в клетке ({CellName(board, propagation.Cell)}) не остаётся ни одного допустимого варианта";

        var check = (int[])current.Clone();
        check[cell] = value;
        var count = solver.CountSolutions(check, board, limit: 1, nodeLimit: 300_000);
        if (count == 0)
            return "поле заходит в тупик и не может быть достроено";

        return null;
    }

    private static (bool Contradiction, int Cell) PropagateSingles(BoardDefinition board, int[] grid, SudokuSolver solver)
    {
        var steps = Math.Min(board.CellCount, 80);
        for (var step = 0; step < steps; step++)
        {
            var masks = new int[board.CellCount];
            var empty = 0;
            var singleCell = -1;
            var singleValue = 0;
            for (var cell = 0; cell < board.CellCount; cell++)
            {
                if (grid[cell] != 0)
                    continue;
                empty++;
                var mask = solver.CandidatesMask(grid, board, cell);
                masks[cell] = mask;
                if (mask == 0)
                    return (true, cell);
                if ((mask & (mask - 1)) == 0)
                {
                    singleCell = cell;
                    singleValue = SingleValue(mask);
                    break;
                }
            }

            if (empty == 0)
                return (false, -1);

            if (singleCell >= 0)
            {
                grid[singleCell] = singleValue;
                continue;
            }

            var hidden = false;
            foreach (var group in board.Groups)
            {
                if (group.Length != board.Size)
                    continue;

                var used = 0;
                foreach (var cell in group)
                {
                    if (grid[cell] != 0)
                        used |= 1 << (grid[cell] - 1);
                }

                for (var value = 1; value <= board.Size; value++)
                {
                    var bit = 1 << (value - 1);
                    if ((used & bit) != 0)
                        continue;
                    var found = -1;
                    var count = 0;
                    foreach (var cell in group)
                    {
                        if (grid[cell] != 0 || (masks[cell] & bit) == 0)
                            continue;
                        found = cell;
                        if (++count > 1)
                            break;
                    }

                    if (count == 1)
                    {
                        grid[found] = value;
                        hidden = true;
                        break;
                    }
                }

                if (hidden)
                    break;
            }

            if (!hidden)
                return (false, -1);
        }

        return (false, -1);
    }

    private static Elimination? ApplyNakedSubset(BoardDefinition board, int[] current, int[] candidates)
    {
        foreach (var group in board.Groups)
        {
            var cells = group.Where(c => current[c] == 0).ToArray();
            if (cells.Length < 2)
                continue;

            var max = Math.Min(4, cells.Length);
            for (var size = 2; size <= max; size++)
            {
                foreach (var combo in Combinations(cells, size))
                {
                    var union = 0;
                    var valid = true;
                    foreach (var cell in combo)
                    {
                        if (candidates[cell] == 0)
                        {
                            valid = false;
                            break;
                        }

                        union |= candidates[cell];
                    }

                    if (!valid || BitOperations.PopCount((uint)union) != size)
                        continue;

                    var affected = cells
                        .Where(c => !combo.Contains(c) && (candidates[c] & union) != 0)
                        .ToArray();
                    if (affected.Length == 0)
                        continue;

                    foreach (var cell in affected)
                        candidates[cell] &= ~union;

                    var digits = DigitsText(Values(union));
                    var text = $"В {UnitName(board, group)} клетки {CellList(board, combo)} могут содержать только {digits}; значит эти цифры заняты ими, и в {CellList(board, affected)} убираем {digits}.";
                    return new Elimination("naked-subset", text);
                }
            }
        }

        return null;
    }

    private static Elimination? ApplyHiddenSubset(BoardDefinition board, int[] current, int[] candidates)
    {
        foreach (var group in board.Groups)
        {
            if (group.Length != board.Size)
                continue;

            var cells = group.Where(c => current[c] == 0).ToArray();
            if (cells.Length < 2)
                continue;

            var digits = Enumerable.Range(1, board.Size)
                .Where(v => cells.Any(c => (candidates[c] & (1 << (v - 1))) != 0))
                .ToArray();
            var max = Math.Min(4, digits.Length);
            for (var size = 2; size <= max; size++)
            {
                foreach (var combo in Combinations(digits, size))
                {
                    var keep = 0;
                    foreach (var digit in combo)
                        keep |= 1 << (digit - 1);

                    var holders = cells.Where(c => (candidates[c] & keep) != 0).ToArray();
                    if (holders.Length != size)
                        continue;

                    var changed = false;
                    foreach (var cell in holders)
                    {
                        var narrowed = candidates[cell] & keep;
                        if (narrowed != candidates[cell])
                        {
                            candidates[cell] = narrowed;
                            changed = true;
                        }
                    }

                    if (!changed)
                        continue;

                    var digitText = DigitsText(combo);
                    var text = $"В {UnitName(board, group)} цифры {digitText} могут стоять только в клетках {CellList(board, holders)}; поэтому остальные цифры из этих клеток убираем.";
                    return new Elimination("hidden-subset", text);
                }
            }
        }

        return null;
    }

    private static Elimination? ApplyLockedCandidates(BoardDefinition board, int[] current, int[] candidates)
    {
        foreach (var groupA in board.Groups)
        {
            if (groupA.Length != board.Size)
                continue;

            var usedA = 0;
            foreach (var cell in groupA)
            {
                if (current[cell] != 0)
                    usedA |= 1 << (current[cell] - 1);
            }

            for (var value = 1; value <= board.Size; value++)
            {
                var bit = 1 << (value - 1);
                if ((usedA & bit) != 0)
                    continue;

                var holders = groupA
                    .Where(c => current[c] == 0 && (candidates[c] & bit) != 0)
                    .ToArray();
                if (holders.Length == 0)
                    continue;

                foreach (var groupB in board.Groups)
                {
                    if (ReferenceEquals(groupA, groupB))
                        continue;
                    if (groupA.Length == groupB.Length && groupA.All(c => groupB.Contains(c)))
                        continue;
                    if (!holders.All(c => groupB.Contains(c)))
                        continue;

                    var affected = groupB
                        .Where(c => current[c] == 0 && !holders.Contains(c) && (candidates[c] & bit) != 0)
                        .ToArray();
                    if (affected.Length == 0)
                        continue;

                    foreach (var cell in affected)
                        candidates[cell] &= ~bit;

                    var text = $"Цифра {ValueText(value)} в {UnitName(board, groupA)} может стоять только в клетках {CellList(board, holders)}, а все они лежат в одной группе ({UnitName(board, groupB)}). Поэтому в {CellList(board, affected)} цифру {ValueText(value)} ставить нельзя.";
                    return new Elimination("locked-candidates", text);
                }
            }
        }

        return null;
    }

    private static bool HasEmptyCandidate(int[] candidates, int[] current)
    {
        for (var cell = 0; cell < current.Length; cell++)
        {
            if (current[cell] == 0 && candidates[cell] == 0)
                return true;
        }

        return false;
    }

    private static SudokuHint RevealHint(BoardDefinition board, int[] current, int[] solution, int[] candidates)
    {
        var bestCell = -1;
        var bestCount = int.MaxValue;
        for (var cell = 0; cell < board.CellCount; cell++)
        {
            if (current[cell] != 0)
                continue;
            var count = BitOperations.PopCount((uint)candidates[cell]);
            if (count < bestCount)
            {
                bestCount = count;
                bestCell = cell;
            }
        }

        if (bestCell < 0)
            bestCell = Enumerable.Range(0, board.CellCount).First(c => current[c] == 0);
        var value = solution[bestCell];
        var options = candidates[bestCell] == 0 ? "нет корректных вариантов" : DigitsText(Values(candidates[bestCell]));
        var text = $"Клетка ({CellName(board, bestCell)}): сейчас в ней возможны {options}. Этот ход требует более глубокого перебора, чем простые правила, поэтому открываю верную цифру {ValueText(value)} из решения. Если хотите решать сами, проверьте, нет ли ошибок в уже введённых цифрах.";
        return new SudokuHint(bestCell, value, "solution", text);
    }

    private static string NakedSingleExplanation(BoardDefinition board, int[] current, int[] candidates, int cell, int value)
    {
        var reasons = new List<string>();
        var explained = 0;
        foreach (var group in board.Groups)
        {
            if (!group.Contains(cell))
                continue;
            var used = new List<int>();
            var usedMask = 0;
            foreach (var other in group)
            {
                if (other == cell || current[other] == 0)
                    continue;
                used.Add(current[other]);
                usedMask |= 1 << (current[other] - 1);
            }

            if (used.Count > 0)
            {
                reasons.Add($"в {UnitName(board, group)} уже стоят {DigitsText(used)}");
                explained |= usedMask;
            }
        }

        var cage = CageFor(board, cell);
        if (cage is not null)
        {
            var used = cage.Cells
                .Where(c => c != cell && current[c] != 0)
                .Select(c => current[c])
                .ToList();
            if (used.Count > 0)
            {
                reasons.Add($"в контуре с суммой {cage.Sum} уже есть {DigitsText(used)}");
                foreach (var usedValue in used)
                    explained |= 1 << (usedValue - 1);
            }
        }

        var excluded = new List<int>();
        for (var v = 1; v <= board.Size; v++)
        {
            if (v == value || (candidates[cell] & (1 << (v - 1))) != 0)
                continue;
            if ((explained & (1 << (v - 1))) == 0)
                excluded.Add(v);
        }

        if (excluded.Count > 0)
            reasons.Add($"остальные цифры ({DigitsText(excluded)}) не подходят по сумме или размерам контура");

        var reasonText = reasons.Count == 0
            ? "все остальные цифры уже исключены ограничениями поля"
            : string.Join("; ", reasons);
        return $"Клетка ({CellName(board, cell)}): остаётся только {ValueText(value)}. Почему: {reasonText}.";
    }

    private static string HiddenSingleExplanation(BoardDefinition board, int[] current, int[] candidates, int[] group, int cell, int value)
    {
        var blocked = new List<string>();
        foreach (var other in group)
        {
            if (other == cell)
                continue;
            if (current[other] != 0)
                continue;
            if ((candidates[other] & (1 << (value - 1))) != 0)
                continue;
            var reason = DescribeReasonForMissing(board, current, other, value, group);
            blocked.Add($"{CellLabel(board, other)} — {reason}");
        }

        var blockedText = blocked.Count > 0
            ? " В остальных пустых клетках она запрещена: " + string.Join("; ", blocked) + "."
            : " Остальные клетки этой линии уже заняты другими цифрами.";
        return $"Клетка ({CellName(board, cell)}): в {UnitName(board, group)} цифра {ValueText(value)} пока не стоит, и поставить её можно только сюда.{blockedText}";
    }

    private static string DescribeReasonForMissing(BoardDefinition board, int[] current, int cell, int value, int[]? skipGroup)
    {
        foreach (var group in board.Groups)
        {
            if (skipGroup is not null && ReferenceEquals(group, skipGroup))
                continue;
            if (!group.Contains(cell))
                continue;
            foreach (var other in group)
            {
                if (other != cell && current[other] == value)
                    return $"в {UnitName(board, group)} уже есть {ValueText(value)} (клетка {CellLabel(board, other)})";
            }
        }

        var cage = CageFor(board, cell);
        if (cage is not null)
        {
            if (cage.Cells.Any(c => c != cell && current[c] == value))
                return $"в контуре с суммой {cage.Sum} уже есть {ValueText(value)}";
            return $"не проходит по сумме контура {cage.Sum}";
        }

        return "не проходит по оставшимся ограничениям";
    }

    private static string? DescribeConflict(BoardDefinition board, int[] grid, int cell, int value, int ignore)
    {
        if (value <= 0)
            return null;
        foreach (var group in board.Groups)
        {
            if (!group.Contains(cell))
                continue;
            foreach (var other in group)
            {
                if (other != cell && other != ignore && grid[other] == value)
                    return $"в {UnitName(board, group)} уже стоит {ValueText(value)} (клетка {CellLabel(board, other)})";
            }
        }

        var cage = CageFor(board, cell);
        if (cage is not null)
        {
            foreach (var other in cage.Cells)
            {
                if (other != cell && other != ignore && grid[other] == value)
                    return $"в контуре с суммой {cage.Sum} уже стоит {ValueText(value)}";
            }
        }

        return null;
    }

    private static Cage? CageFor(BoardDefinition board, int cell)
    {
        foreach (var cage in board.Cages)
        {
            if (cage.Cells.Contains(cell))
                return cage;
        }

        return null;
    }

    private static int SingleValue(int mask) =>
        BitOperations.TrailingZeroCount((uint)mask) + 1;

    private static List<int> Values(int mask)
    {
        var values = new List<int>(16);
        for (var bit = mask; bit != 0; bit &= bit - 1)
            values.Add(BitOperations.TrailingZeroCount((uint)bit) + 1);
        return values;
    }

    private static string DigitsText(IEnumerable<int> values) =>
        string.Join(", ", values.OrderBy(v => v).Select(ValueText));

    private static string ValueText(int value) =>
        value <= 9 ? value.ToString() : $"{value} ({DigitSymbols.Of(value)})";

    private static string CellList(BoardDefinition board, IEnumerable<int> cells)
    {
        var list = cells.Select(c => CellLabel(board, c)).ToList();
        if (list.Count <= 6)
            return string.Join(", ", list);
        return string.Join(", ", list.Take(6)) + $" и ещё {list.Count - 6}";
    }

    private static string UnitName(BoardDefinition board, int[] group)
    {
        if (group.Length == 0)
            return "линии";

        var classic = board.Kind is PuzzleKind.Classic9 or PuzzleKind.Classic16
            or PuzzleKind.Diagonal or PuzzleKind.Jigsaw or PuzzleKind.Killer;

        if (classic)
        {
            var row = group[0] / board.Width;
            if (group.Length == board.Size && group.All(c => c / board.Width == row))
                return $"строке {row + 1}";

            var col = group[0] % board.Width;
            if (group.Length == board.Size && group.All(c => c % board.Width == col))
                return $"столбце {col + 1}";

            if (board.DiagonalCells.Length > 0 && group.All(c => board.DiagonalCells[c]))
                return "диагонали";

            foreach (var cage in board.Cages)
            {
                if (cage.Cells.Length == group.Length && cage.Cells.All(group.Contains))
                    return $"контуре с суммой {cage.Sum}";
            }

            var region = board.RegionOfCell[group[0]];
            if (group.All(c => board.RegionOfCell[c] == region))
            {
                return board.Kind == PuzzleKind.Jigsaw
                    ? $"регионе {region + 1}"
                    : $"блоке {region + 1}";
            }
        }
        else if (board.Kind == PuzzleKind.Hoshi)
        {
            return HoshiLayout.DescribeGroup(group);
        }
        else if (board.Kind == PuzzleKind.Star)
        {
            var name = AstraGroupName(group);
            if (name is not null)
                return name;
        }

        return "линии";
    }

    private static string? AstraGroupName(int[] group)
    {
        for (var s = 0; s < AstraLayout.Sectors; s++)
        {
            var cw = new int[AstraLayout.Rings];
            var ccw = new int[AstraLayout.Rings];
            for (var r = 0; r < AstraLayout.Rings; r++)
            {
                cw[r] = AstraLayout.Index(r, s + r / 2);
                ccw[r] = AstraLayout.Index(r, s - (r + 1) / 2);
            }

            if (SameSet(group, cw))
                return $"линии по часовой стрелке у сектора {s + 1}";
            if (SameSet(group, ccw))
                return $"линии против часовой стрелки у сектора {s + 1}";
        }

        return null;
    }

    private static bool SameSet(int[] a, int[] b)
    {
        if (a.Length != b.Length)
            return false;
        foreach (var cell in a)
        {
            if (!b.Contains(cell))
                return false;
        }

        return true;
    }

    private static IEnumerable<int[]> Combinations(int[] items, int size)
    {
        var buffer = new int[size];
        return Walk(0, 0);

        IEnumerable<int[]> Walk(int start, int depth)
        {
            if (depth == size)
            {
                yield return (int[])buffer.Clone();
                yield break;
            }

            for (var i = start; i <= items.Length - (size - depth); i++)
            {
                buffer[depth] = items[i];
                foreach (var combo in Walk(i + 1, depth + 1))
                    yield return combo;
            }
        }
    }

    private static string CellName(BoardDefinition board, int cell)
    {
        if (board.Kind == PuzzleKind.Star)
        {
            var (ring, sector) = AstraLayout.Coords(cell);
            return $"кольцо {ring + 1}, сектор {sector + 1}";
        }

        if (board.Kind == PuzzleKind.Hoshi)
            return $"клетка {cell + 1}, сектор {HoshiLayout.Sector(cell) + 1}";

        var (row, col) = board.Coords(cell);
        return $"строка {row + 1}, столбец {col + 1}";
    }

    private static string CellLabel(BoardDefinition board, int cell)
    {
        if (board.Kind == PuzzleKind.Star)
        {
            var (ring, sector) = AstraLayout.Coords(cell);
            return $"К{ring + 1}С{sector + 1}";
        }

        if (board.Kind == PuzzleKind.Hoshi)
            return $"№{cell + 1}";

        var (row, col) = board.Coords(cell);
        return $"R{row + 1}C{col + 1}";
    }

    private readonly record struct HiddenSingle(int Cell, int Value, int[] Group);
    private readonly record struct Elimination(string Technique, string Text);
}
