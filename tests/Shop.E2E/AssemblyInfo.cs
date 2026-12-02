using Xunit;

// The E2E scenarios share one stack, one customer and the payment mock's mode: running them in
// parallel would let S2's `fail` mode cancel S1's order (docs/TESTING.md section 5).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
