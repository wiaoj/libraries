using Wiaoj.Resilience.Http;
using Wiaoj.Extensions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit.Options;

public sealed class RetryOptionsTests {
    [Fact]
    public void Defaults_ShouldMatchExpectedValues() {
        RetryOptions options = new();

        Assert.Equal(RetryOptions.DefaultMaxRetryAttempts, options.MaxRetryAttempts);
        Assert.Equal(RetryOptions.DefaultDelay, options.Delay);
        Assert.Equal(RetryOptions.DefaultMaxDelay, options.MaxDelay);
        Assert.Equal(RetryOptions.DefaultBackoffType, options.BackoffType);
        Assert.Equal(RetryOptions.DefaultJitter, options.Jitter);
        Assert.False(options.RetryOnCircuitOpen);
        Assert.Null(options.ShouldRetry);
        Assert.Null(options.OnRetry);
    }

    [Fact]
    public void Validate_ShouldAllowZeroMaxRetriesAndZeroDelay() {
        RetryOptions options = new() {
            MaxRetryAttempts = 0,
            Delay = TimeSpan.Zero,
            MaxDelay = TimeSpan.Zero
        };

        options.Validate();
    }

    [Fact]
    public void Validate_ShouldThrow_WhenMaxRetryAttemptsIsNegative() {
        RetryOptions options = new() { MaxRetryAttempts = -1 };

        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrow_WhenDelayIsNegative() {
        RetryOptions options = new() { Delay = TimeSpan.FromMilliseconds(-1) };

        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrow_WhenMaxDelayIsLessThanDelay() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(10),
            MaxDelay = TimeSpan.FromSeconds(5)
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrow_WhenBackoffTypeIsInvalid() {
        RetryOptions options = new() { BackoffType = (RetryBackoffType)999 };

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
    }

    [Fact]
    public void DeepClone_ShouldCreateIndependentCopy() {
        RetryOptions original = new() {
            MaxRetryAttempts = 5,
            Delay = TimeSpan.FromSeconds(2),
            MaxDelay = TimeSpan.FromSeconds(20),
            BackoffType = RetryBackoffType.Linear,
            Jitter = Jitter.Large,
            RetryOnCircuitOpen = true,
            ShouldRetry = static ex => ex is TimeoutException
        };

        RetryOptions clone = original.DeepClone();
        clone.MaxRetryAttempts = 1;
        clone.Jitter = Percentage.Zero;

        Assert.Equal(5, original.MaxRetryAttempts);
        Assert.Equal(Jitter.Large, original.Jitter);
        Assert.Same(original.ShouldRetry, clone.ShouldRetry);
    }

    [Fact]
    public void Merge_ShouldPreserveDelegatesWhenOtherDelegatesAreNull() {
        Func<Exception, bool> predicate = static ex => ex is InvalidOperationException;
        Func<RetryAttemptContext, ValueTask> hook = static _ => ValueTask.CompletedTask;

        RetryOptions baseOptions = new() {
            MaxRetryAttempts = 2,
            ShouldRetry = predicate,
            OnRetry = hook
        };

        RetryOptions overrideOptions = new() {
            MaxRetryAttempts = 7,
            Delay = TimeSpan.FromSeconds(3),
            MaxDelay = TimeSpan.FromSeconds(60),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero
        };

        RetryOptions merged = baseOptions.Merge(overrideOptions);

        Assert.Equal(7, merged.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(3), merged.Delay);
        Assert.Equal(RetryBackoffType.Constant, merged.BackoffType);
        Assert.Equal(Percentage.Zero, merged.Jitter);
        Assert.Same(predicate, merged.ShouldRetry);
        Assert.Same(hook, merged.OnRetry);
    }

    [Fact]
    public void Merge_ShouldOnlyOverrideExplicitlySetProperties() {
        RetryOptions baseOptions = new() {
            MaxRetryAttempts = 5,
            Delay = TimeSpan.FromSeconds(4),
            MaxDelay = TimeSpan.FromSeconds(40),
            BackoffType = RetryBackoffType.Linear,
            Jitter = Percentage.Zero,
            RetryOnCircuitOpen = true,
            ShouldRetry = static ex => ex is TimeoutException
        };

        RetryOptions partialOverride = new() {
            Jitter = Jitter.Small
        };

        RetryOptions merged = baseOptions.Merge(partialOverride);

        Assert.Equal(5, merged.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(4), merged.Delay);
        Assert.Equal(TimeSpan.FromSeconds(40), merged.MaxDelay);
        Assert.Equal(RetryBackoffType.Linear, merged.BackoffType);
        Assert.Equal(Jitter.Small, merged.Jitter);
        Assert.True(merged.RetryOnCircuitOpen);
        Assert.Same(baseOptions.ShouldRetry, merged.ShouldRetry);
    }

    [Fact]
    public void Merge_ShouldValidateResultingOptions() {
        RetryOptions baseOptions = new() {
            Delay = TimeSpan.FromSeconds(5),
            MaxDelay = TimeSpan.FromSeconds(10)
        };

        RetryOptions invalidOverride = new() {
            Delay = TimeSpan.FromSeconds(20)
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => baseOptions.Merge(invalidOverride));
    }

    [Fact]
    public void HttpRetryOptions_MergeAndDisableForUnsafeHttpMethods_ShouldPreserveExistingRules() {
        HttpRetryOptions baseOptions = new() {
            MaxRetryAttempts = 6,
            BufferRequestContent = true,
            MaxBufferSize = 1024
        };

        HttpRetryOptions merged = baseOptions.Merge(new HttpRetryOptions {
            Jitter = Percentage.Zero
        });

        Assert.Equal(6, merged.MaxRetryAttempts);
        Assert.True(merged.BufferRequestContent);
        Assert.Equal(1024, merged.MaxBufferSize);
        Assert.Equal(Percentage.Zero, merged.Jitter);

        HttpRetryOptions methodFilter = new() {
            ShouldRetryRequest = static req => req.Headers.Contains("X-Retryable")
        };
        methodFilter.DisableForUnsafeHttpMethods();

        using HttpRequestMessage getWithoutHeader = new(HttpMethod.Get, "http://localhost");
        using HttpRequestMessage postWithHeader = new(HttpMethod.Post, "http://localhost");
        postWithHeader.Headers.Add("X-Retryable", "1");
        using HttpRequestMessage getWithHeader = new(HttpMethod.Get, "http://localhost");
        getWithHeader.Headers.Add("X-Retryable", "1");

        Assert.False(methodFilter.ShouldRetryRequest!(getWithoutHeader));
        Assert.False(methodFilter.ShouldRetryRequest!(postWithHeader));
        Assert.True(methodFilter.ShouldRetryRequest!(getWithHeader));
    }
}