using LumaBeauty.Domain.Orders;

namespace LumaBeauty.UnitTests;

/// <summary>PM-2: the complete 5 x 5 fulfilment matrix against DECISIONS.md D-STATUS.</summary>
public sealed class TransitionMatrixTests
{
    // D-STATUS written out literally: the only allowed moves.
    private static readonly HashSet<(FulfillmentStatus From, FulfillmentStatus To)> Allowed = new()
    {
        (FulfillmentStatus.Pending, FulfillmentStatus.Confirmed),
        (FulfillmentStatus.Pending, FulfillmentStatus.Cancelled),
        (FulfillmentStatus.Confirmed, FulfillmentStatus.Shipped),
        (FulfillmentStatus.Confirmed, FulfillmentStatus.Cancelled),
        (FulfillmentStatus.Shipped, FulfillmentStatus.Delivered)
    };

    public static IEnumerable<object[]> AllPairs() =>
        from source in Enum.GetValues<FulfillmentStatus>()
        from target in Enum.GetValues<FulfillmentStatus>()
        select new object[] { source, target };

    [Fact]
    public void The_matrix_covers_exactly_the_five_frozen_statuses()
    {
        // A new status must force a conscious update of this matrix.
        Assert.Equal(
            new[] { "Pending", "Confirmed", "Shipped", "Delivered", "Cancelled" },
            Enum.GetNames<FulfillmentStatus>());
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_from_to_pair_matches_the_frozen_matrix(FulfillmentStatus from, FulfillmentStatus to)
    {
        var expected = Allowed.Contains((from, to));

        Assert.True(
            expected == FulfillmentTransitions.CanTransition(from, to),
            $"{from} -> {to}: expected {(expected ? "allowed" : "forbidden")}.");
    }

    [Fact]
    public void Delivered_and_Cancelled_are_terminal_and_no_status_moves_to_itself()
    {
        foreach (var terminal in new[] { FulfillmentStatus.Delivered, FulfillmentStatus.Cancelled })
        {
            Assert.All(
                Enum.GetValues<FulfillmentStatus>(),
                to => Assert.False(FulfillmentTransitions.CanTransition(terminal, to)));
        }

        Assert.All(
            Enum.GetValues<FulfillmentStatus>(),
            status => Assert.False(FulfillmentTransitions.CanTransition(status, status)));
    }
}
