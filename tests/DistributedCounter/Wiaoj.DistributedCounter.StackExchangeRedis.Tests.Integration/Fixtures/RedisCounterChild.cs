using System.Diagnostics;
using System.IO.Pipes;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

// The worker is another invocation of this test assembly; ordinary test discovery skips it.
// A current-user-only pipe is independent of xUnit's stdout and carries connection details
// without exposing them in command arguments or test output.
internal sealed class RedisCounterChild : IAsyncDisposable {
    public const string PipeVariable = "WIAOJ_COUNTER_TEST_CHILD_PIPE";
    private readonly NamedPipeServerStream _pipe;
    private readonly Process _process;
    private readonly Task<string> _stdout;
    private readonly Task<string> _stderr;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    private RedisCounterChild(NamedPipeServerStream pipe, Process process) {
        this._pipe = pipe;
        this._process = process;
        this._stdout = process.StandardOutput.ReadToEndAsync();
        this._stderr = process.StandardError.ReadToEndAsync();
    }

    public int Id => this._process.Id;

    public static RedisCounterChild Start() => Start<RedisCounterProcessWorker>();

    public static RedisCounterChild Start<TWorker>() {
        string pipeName = "wiaoj-counter-" + Guid.NewGuid().ToString("N");
        NamedPipeServerStream pipe = new(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try {
            ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(typeof(RedisCounterChild).Assembly.Location);
            start.ArgumentList.Add("--filter-class");
            start.ArgumentList.Add(typeof(TWorker).FullName!);
            start.ArgumentList.Add("--minimum-expected-tests");
            start.ArgumentList.Add("1");
            start.Environment[PipeVariable] = pipeName;
            Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Redis counter test child.");
            return new(pipe, process);
        }
        catch {
            pipe.Dispose();
            throw;
        }
    }

    public async Task<string> InitializeAsync(string configuration, string name, CancellationToken cancellationToken) {
        Task connected = this._pipe.WaitForConnectionAsync(cancellationToken);
        Task exited = this._process.WaitForExitAsync(cancellationToken);
        if(await Task.WhenAny(connected, exited) == exited && this._process.HasExited) {
            throw await this.EarlyExitAsync();
        }

        await connected;
        this._reader = new(this._pipe, leaveOpen: true);
        this._writer = new(this._pipe, leaveOpen: true) { AutoFlush = true };
        await this.SendAsync(configuration, cancellationToken);
        return await this.ExchangeAsync(name, cancellationToken);
    }

    public Task SendAsync(string text, CancellationToken cancellationToken) =>
        this._writer!.WriteLineAsync(text.AsMemory(), cancellationToken);

    public async Task<string> ReceiveAsync(CancellationToken cancellationToken) =>
        await this._reader!.ReadLineAsync(cancellationToken) ?? throw await this.EarlyExitAsync();

    public async Task<string> ExchangeAsync(string command, CancellationToken cancellationToken) {
        await this.SendAsync(command, cancellationToken);
        return await this.ReceiveAsync(cancellationToken);
    }

    public async Task FinishAsync(CancellationToken cancellationToken) {
        Assert.Equal("bye", await this.ExchangeAsync("exit", cancellationToken));
        await this._process.WaitForExitAsync(cancellationToken);
        if(this._process.ExitCode != 0) throw await this.EarlyExitAsync();
    }

    private async Task<InvalidOperationException> EarlyExitAsync() {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        await this._process.WaitForExitAsync(timeout.Token);
        return new($"Redis counter child {this.Id} exited ({this._process.ExitCode}).\n{await this._stdout}\n{await this._stderr}");
    }

    public async ValueTask DisposeAsync() {
        await this._pipe.DisposeAsync();
        try {
            if(!this._process.HasExited) {
                try { this._process.Kill(entireProcessTree: true); }
                catch(InvalidOperationException) when(this._process.HasExited) { }
            }

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            await this._process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(this._stdout, this._stderr).WaitAsync(timeout.Token);
        }
        finally { this._process.Dispose(); }
    }
}
