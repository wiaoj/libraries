using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wiaoj.RateLimiting.Tests.Unit.Abstractions;

[Trait("Category", "Unit")]
[Trait("Component", "Abstractions")]
[Trait("Feature", "RateLimitDecision")]
public sealed class RateLimitDecisionTests {
    [Fact]
    public void DirectCases_MatchWithoutProjection() {
        RateLimitDecision allowed = new RateLimitAdmission(3);
        RateLimitDecision denied = new RateLimitRejection(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2);
        Assert.True(allowed is RateLimitAdmission { RemainingQuota: { Value: 3 } });
        Assert.True(denied is RateLimitRejection { Reason: RateLimitRejectionReason.CostExceedsCapacity, RetryAdvice: null, RemainingQuota: { Value: 2 } });
        Assert.False(allowed is RateLimitRejection);
        Assert.False(denied is RateLimitAdmission);
        Assert.True(default(RateLimitDecision) is RateLimitRejection { Reason: RateLimitRejectionReason.Unspecified });
        Assert.Equal(RateLimitRejectionReason.Admitted, allowed.RejectionReason);
        Assert.Equal(RateLimitDecision.Allowed(3), allowed);
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2), denied);
        Assert.Equal(default, RateLimitDecision.Denied(RateLimitRejectionReason.Unspecified));
        Assert.NotEqual(RateLimitDecision.Denied(RateLimitRejectionReason.Unspecified, remaining: 2), denied);
    }

    [Fact]
    public void Cases_RejectInvalidMetadataAndExposeNoSetters() {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new RateLimitAdmission(-1));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new RateLimitRejection(RateLimitRejectionReason.Admitted));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new RateLimitRejection(RateLimitRejectionReason.QuotaExceeded, remaining: -1));
        Assert.ThrowsAny<ArgumentException>(() => new RateLimitRejection(RateLimitRejectionReason.CostExceedsCapacity, TimeSpan.Zero));
        foreach(var type in new[] { typeof(RateLimitDecision), typeof(RateLimitAdmission), typeof(RateLimitRejection) }) {
            Assert.DoesNotContain(type.GetProperties(), property => property.CanWrite);
        }
    }

    [Fact]
    public void TypedMatching_DoesNotAllocate() {
        static long Match(int count) {
            long sum = 0;
            for(int i = 0; i < count; i++) {
                RateLimitDecision decision = (i & 1) == 0
                    ? new RateLimitAdmission(i)
                    : new RateLimitRejection(RateLimitRejectionReason.QuotaExceeded);
                sum += decision switch {
                    RateLimitAdmission admission => admission.RemainingQuota?.Value ?? 0,
                    RateLimitRejection { Reason: RateLimitRejectionReason.QuotaExceeded } => 1,
                    _ => throw new InvalidOperationException()
                };
            }
            return sum;
        }
        Match(10_000);
        // Noise only adds allocations, so the minimum across repetitions is the honest estimate.
        long allocated = long.MaxValue;
        for(int run = 0; run < 3 && allocated != 0; run++) {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long result = Match(100_000);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(2_500_000_000L, result);
        }
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void JsonRoundTrip_PreservesReasonAndAcceptsLegacyPayload() {
        var denied = RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached, TimeSpan.FromSeconds(3));
        var json = JsonSerializer.Serialize(denied);
        Assert.Equal(denied, JsonSerializer.Deserialize<RateLimitDecision>(json));
        var legacy = JsonSerializer.Deserialize<RateLimitDecision>("""{"IsAllowed":false,"Remaining":1}""");
        Assert.Equal(RateLimitRejectionReason.Unspecified, legacy.RejectionReason);
        Assert.Equal(1, legacy.Remaining);
    }

    [Fact]
    public void Json_WebOptionsPreserveFlatShapeAndStringReasons() {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) {
            Converters = { new JsonStringEnumConverter<RateLimitRejectionReason>() }
        };
        RateLimitDecision decision = new RateLimitRejection(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2);
        string json = JsonSerializer.Serialize(decision, options);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(4, document.RootElement.EnumerateObject().Count());
        Assert.False(document.RootElement.GetProperty("isAllowed").GetBoolean());
        Assert.Equal("CostExceedsCapacity", document.RootElement.GetProperty("rejectionReason").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("remaining").GetInt64());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("retryAfter").ValueKind);
        Assert.Equal(decision, JsonSerializer.Deserialize<RateLimitDecision>(json, options));
        var allowed = RateLimitDecision.Allowed(3);
        Assert.Equal(allowed, JsonSerializer.Deserialize<RateLimitDecision>(JsonSerializer.Serialize(allowed, options), options));
    }

    [Fact]
    public void Json_SourceGeneratedConsumerRoundTripsBothCases() {
        var metadata = DecisionConsumerContext.Default.RateLimitDecision;
        RateLimitDecision[] decisions = [
            new RateLimitAdmission(4),
            new RateLimitRejection(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(2), 1)
        ];
        foreach(var decision in decisions) {
            string json = JsonSerializer.Serialize(decision, metadata);
            Assert.Equal(decision, JsonSerializer.Deserialize(json, metadata));
        }
    }

    [Fact]
    public void Json_CasePayloadsPreserveTheirValues() {
        RateLimitAdmission admitted = new(3);
        RateLimitRejection denied = new(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(1), 1);
        Assert.Equal(admitted, JsonSerializer.Deserialize<RateLimitAdmission>(JsonSerializer.Serialize(admitted)));
        Assert.Equal(denied, JsonSerializer.Deserialize<RateLimitRejection>(JsonSerializer.Serialize(denied)));
    }

    [Theory]
    [InlineData("""{"IsAllowed":true,"RejectionReason":2}""")]
    [InlineData("""{"IsAllowed":true,"RetryAfter":"00:00:01"}""")]
    [InlineData("""{"IsAllowed":false,"RejectionReason":3,"RetryAfter":"00:00:01"}""")]
    [InlineData("""{"IsAllowed":false,"Remaining":-1}""")]
    public void Json_RejectsConflictingMetadata(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RateLimitDecision>(json));

    [Fact]
    public void Denied_RejectsInvalidCombinations() {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitDecision.Denied(RateLimitRejectionReason.Admitted));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitDecision.Denied((RateLimitRejectionReason)255));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, remaining: -1));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromTicks(-1)));
        Assert.ThrowsAny<ArgumentException>(() => RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, TimeSpan.Zero));
    }


    public sealed class TheAllowedFactories {

        [Fact]
        public void Allowed_WithoutParameters_InitializesWithAllowedTrueAndNullMetadata() {
            // Act
            RateLimitDecision decision = RateLimitDecision.Allowed();

            // Assert
            Assert.True(decision.IsAllowed);
            Assert.Null(decision.RetryAfter);
            Assert.Null(decision.Remaining);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(100)]
        [InlineData(long.MaxValue)]
        public void Allowed_WithRemaining_InitializesWithExactRemainingValue(long expectedRemaining) {
            // Act
            RateLimitDecision decision = RateLimitDecision.Allowed(expectedRemaining);

            // Assert
            Assert.True(decision.IsAllowed);
            Assert.Null(decision.RetryAfter);
            Assert.Equal(expectedRemaining, decision.Remaining);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(-100)]
        public void Allowed_WithNegativeRemaining_ThrowsArgumentOutOfRangeException(long invalidRemaining) {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitDecision.Allowed(invalidRemaining));
        }
    }

    public sealed class TheDeniedFactories {

        [Fact]
        public void Denied_WithReasonAndRetryAfter_SetsAllowedFalseAndLeavesRemainingUnknown() {
            // Arrange
            TimeSpan retryAfter = TimeSpan.FromSeconds(30);

            // Act
            RateLimitDecision decision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(retryAfter, decision.RetryAfter);
            Assert.Null(decision.Remaining);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(5)]
        [InlineData(50)]
        public void Denied_WithRetryAfterAndRemaining_SetsExactRemainingCapacity(long remainingCapacity) {
            // Arrange
            TimeSpan retryAfter = TimeSpan.FromMinutes(1);

            // Act
            RateLimitDecision decision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter, remainingCapacity);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(retryAfter, decision.RetryAfter);
            Assert.Equal(remainingCapacity, decision.Remaining);
        }

        [Fact]
        public void Denied_WithZeroTimeSpan_PreservesZeroDuration() {
            // Arrange & Act
            RateLimitDecision decision = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.Zero);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(TimeSpan.Zero, decision.RetryAfter);
            Assert.Null(decision.Remaining);
        }

        [Fact]
        public void Denied_WithNegativeRetryAfter_ThrowsArgumentOutOfRangeException() {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(
                () => RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(-1)));
        }

        [Fact]
        public void Denied_WithNegativeRemaining_ThrowsArgumentOutOfRangeException() {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(
                () => RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(10), remaining: -1));
        }
    }

    public sealed class TheRecordStructSemanticsAndEquality {

        [Fact]
        public void DefaultStruct_HasDefaultFieldValues() {
            // Arrange
            RateLimitDecision defaultDecision = default;

            // Assert
            Assert.False(defaultDecision.IsAllowed);
            Assert.Null(defaultDecision.RetryAfter);
            Assert.Null(defaultDecision.Remaining);
        }

        [Fact]
        public void InstancesWithIdenticalValues_AreEqualAndHaveMatchingHashCodes() {
            // Arrange
            RateLimitDecision d1 = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(15), remaining: 2);
            RateLimitDecision d2 = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(15), remaining: 2);

            // Assert
            Assert.Equal(d1, d2);
            Assert.True(d1 == d2);
            Assert.False(d1 != d2);
            Assert.Equal(d1.GetHashCode(), d2.GetHashCode());
        }

        [Fact]
        public void InstancesWithDifferentValues_AreNotEqual() {
            // Arrange
            RateLimitDecision allowed1 = RateLimitDecision.Allowed(5);
            RateLimitDecision allowed2 = RateLimitDecision.Allowed(10);
            RateLimitDecision denied = RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(5), 5);

            // Assert
            Assert.NotEqual(allowed1, allowed2);
            Assert.NotEqual(allowed1, denied);
            Assert.True(allowed1 != allowed2);
            Assert.True(allowed1 != denied);
        }
    }

}

[JsonSerializable(typeof(RateLimitDecision))]
internal partial class DecisionConsumerContext : JsonSerializerContext;
