namespace Serra.Search;

/// <summary>
/// Zeller's ddmin: given a failing configuration, find a 1-minimal failing subset, meaning a subset
/// that fails while removing any single element from it makes it pass. Assumes the empty
/// configuration passes, which the baseline establishes.
/// </summary>
public static class DeltaDebugger
{
    /// <param name="items">The failing configuration.</param>
    /// <param name="fails">Returns true when the given subset fails. Calls may be expensive; callers cache.</param>
    /// <param name="cancellationToken">Stops the search between tests.</param>
    public static async Task<IReadOnlyList<T>> MinimizeAsync<T>(
        IReadOnlyList<T> items, Func<IReadOnlyList<T>, CancellationToken, Task<bool>> fails, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(fails);
        var current = items.ToList();
        var n = 2;
        while (current.Count >= 2)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunks = Split(current, n);
            var reduced = false;

            foreach (var chunk in chunks)
            {
                if (await fails(chunk, cancellationToken).ConfigureAwait(false))
                {
                    current = chunk;
                    n = 2;
                    reduced = true;
                    break;
                }
            }

            if (!reduced && n > 2)
            {
                // With two chunks each complement equals the other chunk, which was just tested.
                foreach (var chunk in chunks)
                {
                    var complement = current.Except(chunk).ToList();
                    if (await fails(complement, cancellationToken).ConfigureAwait(false))
                    {
                        current = complement;
                        n = Math.Max(n - 1, 2);
                        reduced = true;
                        break;
                    }
                }
            }

            if (reduced)
            {
                continue;
            }

            if (n >= current.Count)
            {
                break;
            }

            n = Math.Min(n * 2, current.Count);
        }

        return current;
    }

    private static List<List<T>> Split<T>(List<T> items, int n)
    {
        var chunks = new List<List<T>>(n);
        var start = 0;
        for (var i = 0; i < n; i++)
        {
            var size = (items.Count - start) / (n - i);
            chunks.Add(items.GetRange(start, size));
            start += size;
        }

        return chunks;
    }
}
