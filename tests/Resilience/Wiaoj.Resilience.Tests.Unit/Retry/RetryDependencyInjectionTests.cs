using Wiaoj.Resilience.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit.Retry {

    namespace ScopeA {
        internal sealed class SharedPolicyName;
    }

    namespace ScopeB {
        internal sealed class SharedPolicyName;
    }

    public sealed class RetryDependencyInjectionTests {
        private sealed class TestRetryPolicy;
        private sealed class UnregisteredRetryPolicy;

        [Fact]
        public async Task AddRetry_NamedTypedAndDefault_ShouldResolveAndExecute() {
            ServiceCollection services = new();

            services.AddWiaojResilience(resilience => {
                resilience.AddRetry("named", o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                });

                resilience.AddRetry<TestRetryPolicy>(o => {
                    o.MaxRetryAttempts = 2;
                    o.Delay = TimeSpan.Zero;
                });

                resilience.UseDefaultRetry(o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                });
            });

            using ServiceProvider sp = services.BuildServiceProvider();
            IRetryStrategyFactory factory = sp.GetRequiredService<IRetryStrategyFactory>();

            IRetryStrategy named1 = factory.Create("named");
            IRetryStrategy named2 = factory.Create("named");
            Assert.Same(named1, named2);

            IRetryStrategy defaultStrategy = factory.Create();
            IRetryStrategy<TestRetryPolicy> typed = sp.GetRequiredService<IRetryStrategy<TestRetryPolicy>>();

            int calls = 0;
            int result = await typed.ExecuteAsync("di:typed", _ => {
                calls++;
                if(calls < 3) {
                    throw new TimeoutException("retry");
                }

                return ValueTask.FromResult(55);
            });

            Assert.Equal(55, result);
            Assert.NotNull(defaultStrategy);
        }

        [Fact]
        public void Factory_ShouldThrowForMissingPolicies() {
            ServiceCollection services = new();
            services.AddWiaojResilience(resilience => resilience.AddRetry("only-this"));

            using ServiceProvider sp = services.BuildServiceProvider();
            IRetryStrategyFactory factory = sp.GetRequiredService<IRetryStrategyFactory>();

            Assert.Throws<KeyNotFoundException>(() => factory.Create("missing"));
            Assert.Throws<KeyNotFoundException>(factory.Create<UnregisteredRetryPolicy>);
            Assert.Throws<InvalidOperationException>(factory.Create);
        }

        [Fact]
        public void AddRetry_WithNullConfigure_ShouldThrowArgumentNullException() {
            ServiceCollection services = new();

            Assert.ThrowsAny<ArgumentNullException>(() =>
                services.AddWiaojResilience(resilience => resilience.AddRetry("x", (Action<RetryOptions>)null!)));
        }

        private sealed class GenericMarker<T>;

        [Fact]
        public async Task AddRetry_SameSimpleNameDifferentNamespaceAndGenericArgs_ShouldNotCollide() {
            ServiceCollection services = new();

            services.AddWiaojResilience(resilience => {
                resilience.AddRetry<ScopeA.SharedPolicyName>(o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                });
                resilience.AddRetry<ScopeB.SharedPolicyName>(o => {
                    o.MaxRetryAttempts = 2;
                    o.Delay = TimeSpan.Zero;
                });
                resilience.AddRetry<GenericMarker<int>>(o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.Zero;
                });
                resilience.AddRetry<GenericMarker<string>>(o => {
                    o.MaxRetryAttempts = 3;
                    o.Delay = TimeSpan.Zero;
                });
                resilience.AddRetry(nameof(ScopeA.SharedPolicyName), o => {
                    o.MaxRetryAttempts = 0;
                    o.Delay = TimeSpan.Zero;
                });
            });

            using ServiceProvider sp = services.BuildServiceProvider();

            Assert.Equal(2, await CountAttemptsAsync(sp.GetRequiredService<IRetryStrategy<ScopeA.SharedPolicyName>>()));
            Assert.Equal(3, await CountAttemptsAsync(sp.GetRequiredService<IRetryStrategy<ScopeB.SharedPolicyName>>()));
            Assert.Equal(2, await CountAttemptsAsync(sp.GetRequiredService<IRetryStrategy<GenericMarker<int>>>()));
            Assert.Equal(4, await CountAttemptsAsync(sp.GetRequiredService<IRetryStrategy<GenericMarker<string>>>()));
            Assert.Equal(1, await CountAttemptsAsync(sp.GetRequiredService<IRetryStrategyFactory>().Create(nameof(ScopeA.SharedPolicyName))));

            static async Task<int> CountAttemptsAsync(IRetryStrategy strategy) {
                int calls = 0;
                try {
                    await strategy.ExecuteAsync<int>("collision", _ => {
                        calls++;
                        return ValueTask.FromException<int>(new TimeoutException("fail"));
                    });
                } catch(TimeoutException) { }
                return calls;
            }
        }

        [Fact]
        public async Task TimeProvider_RegisteredAfterAddWiaojResilience_WithTryAdd_ShouldStillBeUsed() {
            ServiceCollection services = new();
            Microsoft.Extensions.Time.Testing.FakeTimeProvider fakeTime = new();

            services.AddWiaojResilience(resilience => {
                resilience.AddRetry("tp-test", o => {
                    o.MaxRetryAttempts = 1;
                    o.Delay = TimeSpan.FromSeconds(5);
                    o.Jitter = Percentage.Zero;
                });
            });
            Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions
                .TryAddSingleton<TimeProvider>(services, fakeTime);

            using ServiceProvider sp = services.BuildServiceProvider();
            IRetryStrategy strategy = sp.GetRequiredService<IRetryStrategyFactory>().Create("tp-test");

            int calls = 0;
            int result = await Helpers.FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
                strategy.ExecuteAsync("tp", _ => {
                    calls++;
                    if(calls == 1) {
                        throw new TimeoutException();
                    }

                    return ValueTask.FromResult(1);
                }), TimeSpan.FromSeconds(1));

            Assert.Equal(1, result);
            Assert.Equal(2, calls);
        }
    }
}