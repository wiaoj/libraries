using System.Diagnostics.CodeAnalysis;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

public sealed class DiagnosticsContractTests {
    private static readonly EndpointId First = EndpointId.From("first");
    private static readonly EndpointId Second = EndpointId.From("second");

    [Fact]
    public void AcquireReportsItsOwnAttemptWithoutSelectingOrPreviewingAgain() {
        EndpointPool<string> pool = new([new(First, "first") { MaxInFlight = 1 }]);
        CountingPolicy policy = new();
        ILoadBalancerDiagnostics<string> diagnostics = new LoadBalancer<string>(pool, policy);

        Assert.True(diagnostics.TryAcquire(default, out var lease, out var acquired));
        LoadBalancingDecision denied;
        using(lease) {
            Assert.Equal(LoadBalancingDecisionReason.Selected, acquired.Reason);
            Assert.Equal(lease.EndpointId, acquired.SelectedEndpointId);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            Assert.False(diagnostics.TryAcquire(default, out var deniedLease, out denied));
            Assert.Null(deniedLease);
            Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, denied.Reason);
            Assert.Equal(1, denied.Saturated);
            Assert.Equal(1, policy.AcquisitionCalls);
            Assert.Equal(0, policy.PreviewCalls);
        }
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(LoadBalancingDecisionReason.Selected, diagnostics.Preview(default).Reason);
        Assert.Equal(LoadBalancingDecisionReason.NoEligibleBackends, denied.Reason);
    }

    [Fact]
    public void PreviewNeitherReservesNorAdvancesPolicy() {
        EndpointPool<string> pool = new([new(First, "first"), new(Second, "second")]);
        CountingPolicy policy = new();
        ILoadBalancerDiagnostics<string> diagnostics = new LoadBalancer<string>(pool, policy);
        Assert.Equal(First, diagnostics.Preview(default).SelectedEndpointId);
        Assert.Equal(First, diagnostics.Preview(default).SelectedEndpointId);
        Assert.Equal(2, policy.PreviewCalls);
        Assert.Equal(0, policy.AcquisitionCalls);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));

        Assert.True(diagnostics.TryAcquire(default, out var first, out _));
        using(first)
            Assert.Equal(First, first.EndpointId);
        Assert.Equal(Second, diagnostics.Preview(default).SelectedEndpointId);
        Assert.True(diagnostics.TryAcquire(default, out var second, out _));
        using(second)
            Assert.Equal(Second, second.EndpointId);
        Assert.Equal(2, policy.AcquisitionCalls);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public void UnsupportedPolicyOrFilterReportsUnsupportedWithoutInvokingEither() {
        EndpointPool<string> pool = new([new(First, "first"), new(Second, "second")]);
        ILoadBalancerDiagnostics<string> roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, roundRobin.Preview(default).Reason);
        Assert.True(roundRobin.TryAcquire(default, out var first, out _));
        using(first)
            Assert.Equal(First, first.EndpointId);

        CountingPolicy policy = new();
        ILoadBalancerDiagnostics<string> filtered = new LoadBalancer<string>(pool, policy, new() {
            Filter = static (IEndpointState<string> _, in LoadBalancingContext _) =>
                throw new InvalidOperationException("Preview must not invoke the supplied filter.")
        });
        Assert.Equal(LoadBalancingDecisionReason.PreviewUnsupported, filtered.Preview(default).Reason);
        Assert.Equal(0, policy.PreviewCalls);
        Assert.Equal(0, policy.AcquisitionCalls);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public void ExistingSelectorNeedNotImplementDiagnostics() {
        ILoadBalancer<string> selector = new LegacySelector();
        Assert.False(selector.TryAcquire(default, out var lease));
        Assert.Null(lease);
        Assert.False(selector is ILoadBalancerDiagnostics<string>);
    }

    private sealed class LegacySelector : ILoadBalancer<string> {
        public string PolicyName => "legacy";
        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<string>? lease) {
            lease = null;
            return false;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<string>? lease) {
            lease = null;
            return false;
        }
    }

    private sealed class CountingPolicy : ILoadBalancingPolicy<string>, IPreviewableLoadBalancingPolicy<string> {
        public int AcquisitionCalls { get; private set; }
        public int PreviewCalls { get; private set; }
        public string Name => "counting";
        public IEndpointState<string> Select(ReadOnlySpan<IEndpointState<string>> eligibleCandidates,
            in LoadBalancingContext context) => eligibleCandidates[AcquisitionCalls++ % eligibleCandidates.Length];
        public bool TryPreview(ReadOnlySpan<IEndpointState<string>> eligibleCandidates,
            in LoadBalancingContext context, out IEndpointState<string>? selection) {
            PreviewCalls++;
            selection = eligibleCandidates[AcquisitionCalls % eligibleCandidates.Length];
            return true;
        }
    }
}
