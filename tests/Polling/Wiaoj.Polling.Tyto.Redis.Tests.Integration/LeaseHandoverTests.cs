using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using Testcontainers.Redis;
using Xunit;

namespace Wiaoj.Polling.Tyto.Redis.Tests.Integration;

public sealed class LeaseHandoverTests {
    [Theory]
    [InlineData("graceful")]
    [InlineData("loss")]
    public async Task Two_independent_workers_handover_actual_Tyto_lease(string mode) {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromMinutes(7));
        CancellationToken ct = watchdog.Token;
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        string assembly = Path.Combine(AppContext.BaseDirectory, "polling-worker", "Wiaoj.Polling.Tyto.Redis.Worker.dll");
        Assert.True(File.Exists(assembly), "Independent Tyto lease worker artifact missing.");
        for(int run = 0; run < 3; run++) {
            string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            await using RedisContainer container = new RedisBuilder("redis:7-alpine")
                .WithCommand("redis-server", "--save", "", "--appendonly", "no", "--requirepass", password)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("redis-cli", "-a", password, "-e", "PING"))
                .Build();
            await container.StartAsync(ct);
            var start = new ProcessStartInfo("python3") { UseShellExecute = false };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "orchestrate.py"));
            start.ArgumentList.Add("--dotnet");
            start.ArgumentList.Add(dotnet);
            start.ArgumentList.Add("--worker");
            start.ArgumentList.Add(assembly);
            start.ArgumentList.Add("--port");
            start.ArgumentList.Add(container.GetMappedPublicPort(6379).ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--mode");
            start.ArgumentList.Add(mode);
            start.Environment["POLLING454_FIXTURE_PASSWORD"] = password;
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the fixture orchestrator.");
            try {
                await process.WaitForExitAsync(ct);
                if(process.ExitCode != 0) throw new InvalidOperationException($"Lease fixture {mode} failed (attempt {run + 1}).");
            }
            finally {
                if(!process.HasExited) {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
    }
}
