using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Tally.Core.Persistence;

public sealed class SqliteWriteQueue : IAsyncDisposable
{
    private readonly TallyDatabase _database;
    private readonly Channel<Func<SqliteConnection, Task>> _channel;
    private readonly Task _workerTask;
    private readonly Action<Exception>? _onError;
    private bool _disposed;

    public SqliteWriteQueue(TallyDatabase database, Action<Exception>? onError = null)
    {
        _database = database;
        _onError = onError;
        _channel = Channel.CreateUnbounded<Func<SqliteConnection, Task>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _workerTask = Task.Run(ProcessLoopAsync);
    }

    public void Enqueue(Func<SqliteConnection, Task> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _channel.Writer.TryWrite(work);
    }

    public Task<T> ExecuteAsync<T>(Func<SqliteConnection, Task<T>> work, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (ct.CanBeCanceled)
        {
            ct.Register(() => tcs.TrySetCanceled(ct));
        }

        _channel.Writer.TryWrite(async conn =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }

            try
            {
                var result = await work(conn);
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        return tcs.Task;
    }

    public Task ExecuteAsync(Func<SqliteConnection, Task> work, CancellationToken ct = default)
    {
        return ExecuteAsync<bool>(async conn =>
        {
            await work(conn);
            return true;
        }, ct);
    }

    public Task FlushAsync(CancellationToken ct = default)
    {
        return ExecuteAsync(_ => Task.CompletedTask, ct);
    }

    private async Task ProcessLoopAsync()
    {
        await using var conn = _database.OpenConnection();
        await _database.InitializeAsync(conn);

        await foreach (var item in _channel.Reader.ReadAllAsync())
        {
            try
            {
                await item(conn);
            }
            catch (Exception ex)
            {
                _onError?.Invoke(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        await _workerTask;
    }
}
