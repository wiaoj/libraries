namespace Wiaoj.RateLimiting.Tests.Unit.Abstractions;

[Trait("Category", "Unit")]
[Trait("Component", "Abstractions")]
[Trait("Feature", "RateLimitDecision")]
public sealed class RateLimitDecisionTests {
    [Fact]
    public void WithRetryAfter_RejectsImpossibleAdvice() {
        var oversized = RateLimitDecision.DeniedFor(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2);
        Assert.Throws<ArgumentException>(() => oversized with { RetryAfter = TimeSpan.FromSeconds(3) });
        Assert.Throws<ArgumentException>(() => RateLimitDecision.Allowed() with { RetryAfter = TimeSpan.Zero });
        Assert.Throws<ArgumentException>(() => new RateLimitDecision(true, TimeSpan.Zero, 2));
    }

    [Fact]
    public void WithAdmission_ClearsDenialStateAndPreservesValueEquality() {
        RateLimitDecision[] denials = [
            RateLimitDecision.DeniedFor(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2),
            RateLimitDecision.DeniedFor(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(1), 2)
        ];
        foreach(var denied in denials) {
            var admitted = denied with { IsAllowed = true };
            var expected = RateLimitDecision.Allowed(2);
            Assert.Equal(expected, admitted);
            Assert.Equal(expected.GetHashCode(), admitted.GetHashCode());
            Assert.Null(admitted.RetryAfter);
            Assert.Equal(RateLimitRejectionReason.Unspecified, (admitted with { IsAllowed = false }).RejectionReason);
            var json = System.Text.Json.JsonSerializer.Serialize(admitted);
            Assert.Equal(admitted, System.Text.Json.JsonSerializer.Deserialize<RateLimitDecision>(json));
        }
    }

    [Fact]
    public void ConstructorAndCopies_RejectNegativeMetadata() {
        var decision = RateLimitDecision.Denied(TimeSpan.Zero);
        var negative = TimeSpan.FromTicks(-1);
        Assert.Throws<ArgumentOutOfRangeException>(() => decision with { RetryAfter = negative });
        Assert.Throws<ArgumentOutOfRangeException>(() => decision with { Remaining = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateLimitDecision(false, negative, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateLimitDecision(false, null, -1));
    }

    [Fact]
    public void UnionCases_PreserveLegacyAndExplicitDecisions() {
        RateLimitDecision allowed = RateLimitDecision.Allowed(3);
        RateLimitDecision denied = RateLimitDecision.DeniedFor(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2);
        Assert.True(allowed.AsOutcome() is RateLimitAdmission { Remaining: 3 });
        Assert.True(denied.AsOutcome() is RateLimitRejection { Reason: RateLimitRejectionReason.CostExceedsCapacity, RetryAfter: null, Remaining: 2 });
        RateLimitOutcome explicitCase = new RateLimitRejection(RateLimitRejectionReason.StoreUnavailable);
        Assert.True(explicitCase is RateLimitRejection { Reason: RateLimitRejectionReason.StoreUnavailable });
        Assert.True(default(RateLimitOutcome) is RateLimitRejection { Reason: RateLimitRejectionReason.Unspecified });
        Assert.Equal(RateLimitRejectionReason.None, allowed.RejectionReason);
        Assert.Equal(RateLimitRejectionReason.Unspecified, default(RateLimitDecision).RejectionReason);
        Assert.Equal(RateLimitRejectionReason.Unspecified, RateLimitDecision.Denied(default).RejectionReason);
        Assert.Equal(new RateLimitDecision(false, null, 2), RateLimitDecision.DeniedFor(RateLimitRejectionReason.Unspecified, remaining: 2));
        Assert.NotEqual(new RateLimitDecision(false, null, 2), denied);
        var (ok, delay, left) = denied;
        Assert.False(ok);
        Assert.Null(delay);
        Assert.Equal(2, left);
    }

    [Fact]
    public void JsonRoundTrip_PreservesReasonAndAcceptsLegacyPayload() {
        var denied = RateLimitDecision.DeniedFor(RateLimitRejectionReason.PartitionLimitReached, TimeSpan.FromSeconds(3));
        var json = System.Text.Json.JsonSerializer.Serialize(denied);
        Assert.Equal(denied, System.Text.Json.JsonSerializer.Deserialize<RateLimitDecision>(json));
        var legacy = System.Text.Json.JsonSerializer.Deserialize<RateLimitDecision>("""{"IsAllowed":false,"Remaining":1}""");
        Assert.Equal(RateLimitRejectionReason.Unspecified, legacy.RejectionReason);
        Assert.Equal(1, legacy.Remaining);
    }

    [Fact]
    public void DeniedFor_RejectsInvalidCombinations() {
        Assert.Throws<ArgumentOutOfRangeException>(() => RateLimitDecision.DeniedFor(RateLimitRejectionReason.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateLimitDecision.DeniedFor((RateLimitRejectionReason)255));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateLimitDecision.DeniedFor(RateLimitRejectionReason.QuotaExceeded, remaining: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateLimitDecision.DeniedFor(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentException>(() => RateLimitDecision.DeniedFor(RateLimitRejectionReason.CostExceedsCapacity, TimeSpan.Zero));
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
        public void Denied_WithRetryAfterOnly_SetsAllowedFalseAndDefaultsRemainingToZero() {
            // Arrange
            TimeSpan retryAfter = TimeSpan.FromSeconds(30);

            // Act
            RateLimitDecision decision = RateLimitDecision.Denied(retryAfter);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(retryAfter, decision.RetryAfter);
            Assert.Equal(0, decision.Remaining);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(5)]
        [InlineData(50)]
        public void Denied_WithRetryAfterAndRemaining_SetsExactRemainingCapacity(long remainingCapacity) {
            // Arrange
            TimeSpan retryAfter = TimeSpan.FromMinutes(1);

            // Act
            RateLimitDecision decision = RateLimitDecision.Denied(retryAfter, remainingCapacity);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(retryAfter, decision.RetryAfter);
            Assert.Equal(remainingCapacity, decision.Remaining);
        }

        [Fact]
        public void Denied_WithZeroTimeSpan_PreservesZeroDuration() {
            // Arrange & Act
            RateLimitDecision decision = RateLimitDecision.Denied(TimeSpan.Zero);

            // Assert
            Assert.False(decision.IsAllowed);
            Assert.Equal(TimeSpan.Zero, decision.RetryAfter);
            Assert.Equal(0, decision.Remaining);
        }

        [Fact]
        public void Denied_WithNegativeRetryAfter_ThrowsArgumentOutOfRangeException() {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(
                () => RateLimitDecision.Denied(TimeSpan.FromSeconds(-1)));
        }

        [Fact]
        public void Denied_WithNegativeRemaining_ThrowsArgumentOutOfRangeException() {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(
                () => RateLimitDecision.Denied(TimeSpan.FromSeconds(10), remaining: -1));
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
            RateLimitDecision d1 = RateLimitDecision.Denied(TimeSpan.FromSeconds(15), remaining: 2);
            RateLimitDecision d2 = RateLimitDecision.Denied(TimeSpan.FromSeconds(15), remaining: 2);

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
            RateLimitDecision denied = RateLimitDecision.Denied(TimeSpan.FromSeconds(5), 5);

            // Assert
            Assert.NotEqual(allowed1, allowed2);
            Assert.NotEqual(allowed1, denied);
            Assert.True(allowed1 != allowed2);
            Assert.True(allowed1 != denied);
        }
    }

    public sealed class ThePatternMatchingAndDeconstruction {

        [Fact]
        public void PatternMatching_CorrectlyIdentifiesAllowedAndDeniedStates() {
            // Arrange
            RateLimitDecision allowed = RateLimitDecision.Allowed(10);
            RateLimitDecision denied = RateLimitDecision.Denied(TimeSpan.FromSeconds(5));

            // Act
            bool isAllowedRecognized = allowed is { IsAllowed: true, Remaining: > 0 };
            bool isDeniedRecognized = denied is { IsAllowed: false, RetryAfter: not null };

            // Assert
            Assert.True(isAllowedRecognized);
            Assert.True(isDeniedRecognized);
        }

        [Fact]
        public void PositionalDeconstruction_ExtractsAllPropertiesCorrectly() {
            // Arrange
            TimeSpan expectedRetry = TimeSpan.FromSeconds(45);
            const long expectedRemaining = 3;
            RateLimitDecision decision = RateLimitDecision.Denied(expectedRetry, expectedRemaining);

            // Act: Deconstruct via record struct positional matching
            (bool isAllowed, TimeSpan? retryAfter, long? remaining) = decision;

            // Assert
            Assert.False(isAllowed);
            Assert.Equal(expectedRetry, retryAfter);
            Assert.Equal(expectedRemaining, remaining);
        }
    }
}