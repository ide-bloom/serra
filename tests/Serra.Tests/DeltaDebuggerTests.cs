using AwesomeAssertions;
using Serra.Search;
using Xunit;

namespace Serra.Tests;

public class DeltaDebuggerTests
{
    private static Task<IReadOnlyList<int>> Run(IReadOnlyList<int> items, Func<IReadOnlyList<int>, bool> fails, List<IReadOnlyList<int>>? log = null) =>
        DeltaDebugger.MinimizeAsync(items, (subset, _) =>
        {
            log?.Add(subset);
            return Task.FromResult(fails(subset));
        }, CancellationToken.None);

    [Fact]
    public async Task Finds_a_single_culprit()
    {
        var result = await Run([.. Enumerable.Range(0, 16)], s => s.Contains(11));
        result.Should().Equal(11);
    }

    [Fact]
    public async Task Finds_an_interaction_that_needs_two_elements()
    {
        var result = await Run([.. Enumerable.Range(0, 20)], s => s.Contains(3) && s.Contains(17));
        result.Should().BeEquivalentTo([3, 17]);
    }

    [Fact]
    public async Task Finds_a_three_way_interaction()
    {
        var result = await Run([.. Enumerable.Range(0, 12)], s => s.Contains(1) && s.Contains(6) && s.Contains(10));
        result.Should().BeEquivalentTo([1, 6, 10]);
    }

    [Fact]
    public async Task Result_is_one_minimal_when_several_culprits_exist()
    {
        bool Fails(IReadOnlyList<int> s) => s.Contains(2) || (s.Contains(5) && s.Contains(9));
        var result = await Run([.. Enumerable.Range(0, 10)], Fails);
        Fails(result).Should().BeTrue();
        foreach (var item in result)
        {
            Fails([.. result.Where(x => x != item)]).Should().BeFalse("removing any element of a 1-minimal subset makes it pass");
        }
    }

    [Fact]
    public async Task Single_item_input_is_returned_without_testing()
    {
        var log = new List<IReadOnlyList<int>>();
        var result = await Run([7], _ => true, log);
        result.Should().Equal(7);
        log.Should().BeEmpty();
    }

    [Fact]
    public async Task Uses_far_fewer_tests_than_exhaustive_search()
    {
        var log = new List<IReadOnlyList<int>>();
        await Run([.. Enumerable.Range(0, 32)], s => s.Contains(30), log);
        log.Count.Should().BeLessThan(32);
    }

    [Fact]
    public async Task Honors_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var act = () => DeltaDebugger.MinimizeAsync<int>([1, 2, 3], (_, _) => Task.FromResult(true), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
