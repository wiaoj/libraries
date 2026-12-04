using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace Wiaoj.Webhooks.Transports.InMemory.Internal;

/// <summary>Bounded, unit-cost round robin over partitions that can currently dispatch work.</summary>
internal sealed class FairWebhookChannel : Channel<WebhookDeliveryJob> {
    private readonly object _gate = new();
    private readonly Dictionary<WebhookPartitionKey, Partition> _partitions = new(WebhookPartitionKey.Comparer);
    private readonly Queue<Partition> _ready = new();
    private readonly int _capacity;
    private readonly int _partitionCapacity;
    private readonly int _maxActive;
    private TaskCompletionSource _readChanged = NewSignal();
    private TaskCompletionSource _spaceChanged = NewSignal();
    private readonly TaskCompletionSource _completion = NewSignal();
    private int _buffered;
    private bool _closed;

    internal FairWebhookChannel(int capacity, FairWebhookQueueOptions options) {
        if(options.MaxBufferedJobsPerPartition < 1 || options.MaxBufferedJobsPerPartition >= capacity) {
            throw new ArgumentOutOfRangeException(nameof(options), "Partition capacity must be positive and less than total capacity.");
        }
        if(options.MaxConcurrentExecutionsPerPartition < 1) {
            throw new ArgumentOutOfRangeException(nameof(options), "Per-partition concurrency must be positive.");
        }

        this._capacity = capacity;
        this._partitionCapacity = options.MaxBufferedJobsPerPartition;
        this._maxActive = options.MaxConcurrentExecutionsPerPartition;
        this.Reader = new FairReader(this);
        this.Writer = new FairWriter(this);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Pulse(ref TaskCompletionSource changed) {
        TaskCompletionSource previous = changed;
        changed = NewSignal();
        previous.TrySetResult();
    }

    private void Ready(Partition partition) {
        if(!partition.Ready && partition.Jobs.Count > 0 && partition.Active < this._maxActive) {
            partition.Ready = true;
            this._ready.Enqueue(partition);
            Pulse(ref this._readChanged);
        }
    }

    private bool TryEnqueue(WebhookDeliveryJob job) {
        if(this._closed || this._buffered == this._capacity) {
            return false;
        }

        if(!this._partitions.TryGetValue(job.PartitionKey, out Partition? partition)) {
            partition = new();
            this._partitions.Add(job.PartitionKey, partition);
        }

        if(partition.Jobs.Count == this._partitionCapacity) {
            return false;
        }

        partition.Jobs.Enqueue(job);
        this._buffered++;
        this.Ready(partition);
        return true;
    }

    internal void Release(WebhookPartitionKey key) {
        lock(this._gate) {
            Partition partition = this._partitions[key];
            partition.Active--;
            this.Ready(partition);
            if(partition.Active == 0 && partition.Jobs.Count == 0) {
                this._partitions.Remove(key);
            }
        }
    }

    private sealed class Partition {
        internal Queue<WebhookDeliveryJob> Jobs { get; } = new();
        internal TaskCompletionSource SpaceChanged = NewSignal();
        internal int Active;
        internal bool Ready;
    }

    private sealed class FairReader(FairWebhookChannel owner) : ChannelReader<WebhookDeliveryJob> {
        public override Task Completion => owner._completion.Task;

        public override bool TryRead([MaybeNullWhen(false)] out WebhookDeliveryJob item) {
            lock(owner._gate) {
                if(!owner._ready.TryDequeue(out Partition? partition)) {
                    item = null;
                    return false;
                }

                partition.Ready = false;
                partition.Active++;
                item = partition.Jobs.Dequeue();
                owner._buffered--;
                owner.Ready(partition);
                Pulse(ref partition.SpaceChanged);
                Pulse(ref owner._spaceChanged);
                if(owner._closed && owner._buffered == 0) {
                    owner._completion.TrySetResult();
                    Pulse(ref owner._readChanged);
                }
                return true;
            }
        }

        public override async ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) {
            while(true) {
                cancellationToken.ThrowIfCancellationRequested();
                Task signal;
                lock(owner._gate) {
                    if(owner._ready.Count != 0) {
                        return true;
                    }
                    if(owner._closed && owner._buffered == 0) {
                        return false;
                    }
                    signal = owner._readChanged.Task;
                }
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class FairWriter(FairWebhookChannel owner) : ChannelWriter<WebhookDeliveryJob> {
        public override bool TryWrite(WebhookDeliveryJob item) {
            lock(owner._gate) {
                return owner.TryEnqueue(item);
            }
        }

        public override async ValueTask WriteAsync(WebhookDeliveryJob item, CancellationToken cancellationToken = default) {
            while(true) {
                Task signal;
                lock(owner._gate) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if(owner._closed) {
                        throw new ChannelClosedException();
                    }
                    if(owner.TryEnqueue(item)) {
                        return;
                    }
                    signal = owner._partitions.TryGetValue(item.PartitionKey, out Partition? partition)
                        && partition.Jobs.Count == owner._partitionCapacity
                        ? partition.SpaceChanged.Task : owner._spaceChanged.Task;
                }
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public override async ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default) {
            while(true) {
                cancellationToken.ThrowIfCancellationRequested();
                Task signal;
                lock(owner._gate) {
                    if(owner._closed) {
                        return false;
                    }
                    if(owner._buffered < owner._capacity) {
                        return true;
                    }
                    signal = owner._spaceChanged.Task;
                }
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public override bool TryComplete(Exception? error = null) {
            lock(owner._gate) {
                if(owner._closed) {
                    return false;
                }
                owner._closed = true;
                foreach(Partition partition in owner._partitions.Values) {
                    Pulse(ref partition.SpaceChanged);
                }
                Pulse(ref owner._spaceChanged);
                Pulse(ref owner._readChanged);
                if(owner._buffered == 0) {
                    owner._completion.TrySetResult();
                }
                return true;
            }
        }
    }
}
