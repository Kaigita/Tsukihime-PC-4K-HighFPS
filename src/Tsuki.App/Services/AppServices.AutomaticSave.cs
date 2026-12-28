using Tsuki.Engine.Save;
using Tsuki.Ui;

namespace Tsuki.App.Services;

/// <summary>
/// A single ordered stream of file replacements. The game thread owns the queue, the
/// worker sees only immutable snapshots. Bound queued bytes by limiting generations.
/// </summary>
internal sealed class AutomaticSaveQueue
{
    private readonly Queue<(Task Write, Action? Completed)> _writes = new();
    private Task _tail = Task.CompletedTask;

    internal void Enqueue(Action write, Action<Exception> failure, Action? completed = null)
    {
        Drain(failure, wait: false);
        if (_writes.Count >= 3)
        {
            FinishFirst(failure);
        }

        Task previous = _tail;
        _tail = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception e) when (IsSaveError(e))
            {
                // The main thread observes this failure via FinishFirst. A later
                // save must still get a chance to replace a temporarily locked file.
            }

            write();
        });
        // Keep UI callbacks on the owner thread. The worker owns just the snapshot.
        _writes.Enqueue((_tail, completed));
    }

    internal void Drain(Action<Exception> failure, bool wait)
    {
        while (_writes.TryPeek(out var next) && (wait || next.Write.IsCompleted))
        {
            FinishFirst(failure);
        }
    }

    private void FinishFirst(Action<Exception> failure)
    {
        (Task first, Action? completed) = _writes.Dequeue();
        if (_writes.Count == 0)
        {
            _tail = Task.CompletedTask;
        }

        try
        {
            first.GetAwaiter().GetResult();
        }
        catch (Exception e) when (IsSaveError(e))
        {
            failure(e);
            return;
        }

        // A later successful write must not acknowledge a previous failure.
        completed?.Invoke();
    }

    internal static bool IsSaveError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException;
}

public sealed partial class AppServices
{
    // The desktop loop owns and drains this queue. Other hosts keep synchronous commits.
    internal AutomaticSaveQueue? AutomaticWrites { get; init; }

    private void OnWriteError(Exception e) => ReportSaveFailure(_parts.SavePath!, e);

    // Apply a slider edit immediately, but avoid flushing an entire save for each
    // intermediate pointer position. Make the first edit durable without waiting
    // for another input. Keep checkpointing during a long continuous drag.
    private const int QuietTicks = 6;
    private const int MaxEditTicks = 30;
    private long _configQuietAt;
    private long _configDue;
    private bool _pendingConfig;

    private void SaveConfigChange(ConfigChange change)
    {
        if (AutomaticWrites is null || _parts.SavePath is null)
        {
            Commit();
            return;
        }

        bool first = _frame >= _configQuietAt;
        _configQuietAt = _frame + QuietTicks;
        if (first || change is ConfigChange.Language or ConfigChange.Reset)
        {
            _configDue = _frame + MaxEditTicks;
            CommitAutomatic();
            return;
        }

        _pendingConfig = true;
    }

    internal void CommitAutomatic() => QueueCommit(null);

    private void QueueCommit(Action? completed)
    {
        _pendingConfig = false; // this snapshot includes all settings up to the current tick
        if (RefreshBackupAfterRecovery || AutomaticWrites is null || _parts.SavePath is not { } path)
        {
            if (Commit())
            {
                completed?.Invoke();
            }

            return;
        }

        RetryTrophyWrite(now: false);
        try
        {
            AutomaticWrites.Enqueue(SaveFile.PrepareCommit(path, Store, Host.Vars), OnWriteError, completed);
        }
        catch (Exception e) when (AutomaticSaveQueue.IsSaveError(e))
        {
            ReportSaveFailure(path, e);
        }
    }

    private void PollAutomaticSaves()
    {
        AutomaticWrites?.Drain(OnWriteError, wait: false);
        if (_pendingConfig && (_frame >= _configQuietAt || _frame >= _configDue))
        {
            _configDue = _frame + MaxEditTicks;
            CommitAutomatic();
        }
    }

    internal void FlushAutomaticSaves()
    {
        if (_pendingConfig)
        {
            CommitAutomatic();
        }

        AutomaticWrites?.Drain(OnWriteError, wait: true);
    }
}
