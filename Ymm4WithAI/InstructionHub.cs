namespace Ymm4WithAI;

internal enum InstructionStatus
{
    Pending,
    Received,
    InProgress,
    Completed,
    Failed,
    Cancelled
}

internal sealed record InstructionContext(
    string TimelineName,
    double Fps,
    int CurrentFrame,
    int TimelineLength,
    object[] SelectedItems,
    object? Permissions = null,
    int? TimelineItemCount = null,
    object[]? TimelineItems = null,
    string[]? Characters = null);

internal sealed record InstructionEntry(
    Guid Id,
    string Text,
    DateTimeOffset CreatedAt,
    InstructionContext? Context,
    InstructionStatus Status,
    string? Reply = null,
    DateTimeOffset? UpdatedAt = null,
    ChatMode Mode = ChatMode.External)
{
    public object ToPayload() => new
    {
        id = Id,
        text = Text,
        status = FormatStatus(Status),
        createdAt = CreatedAt,
        updatedAt = UpdatedAt,
        reply = Reply,
        context = Context is null ? null : new
        {
            timelineName = Context.TimelineName,
            fps = Context.Fps,
            currentFrame = Context.CurrentFrame,
            timelineLength = Context.TimelineLength,
            selectedItemCount = Context.SelectedItems.Length,
            selectedItems = Context.SelectedItems,
            permissions = Context.Permissions,
            timelineItemCount = Context.TimelineItemCount,
            timelineItems = Context.TimelineItems,
            characters = Context.Characters
        }
    };

    public static string FormatStatus(InstructionStatus status) => status switch
    {
        InstructionStatus.Pending => "pending",
        InstructionStatus.Received => "received",
        InstructionStatus.InProgress => "in-progress",
        InstructionStatus.Completed => "completed",
        InstructionStatus.Failed => "failed",
        InstructionStatus.Cancelled => "cancelled",
        _ => "pending"
    };

    public static InstructionStatus ParseReplyStatus(string? value) =>
        string.IsNullOrWhiteSpace(value) ? InstructionStatus.Completed
        : value.Trim().ToLowerInvariant() switch
        {
            "completed" or "done" => InstructionStatus.Completed,
            "in-progress" or "in_progress" or "working" => InstructionStatus.InProgress,
            "failed" or "error" => InstructionStatus.Failed,
            _ => throw new ArgumentException("Status must be one of: completed, in-progress, failed.")
        };
}

internal static class InstructionHub
{
    private const int MaxEntries = 100;
    private static readonly object Gate = new();
    private static readonly List<InstructionEntry> Entries = [];
    private static readonly LinkedList<TaskCompletionSource<InstructionEntry>> Waiters = [];

    public static event Action? StateChanged;
    public static void SettingsChanged() => NotifyChanged();

    public static int WaitingClientCount
    {
        get { lock (Gate) return Waiters.Count; }
    }

    public static int PendingCount
    {
        get { lock (Gate) return Entries.Count(e => e.Mode == ChatMode.External && e.Status == InstructionStatus.Pending); }
    }

    public static InstructionEntry Enqueue(string text, InstructionContext? context, ChatMode mode = ChatMode.External)
    {
        string trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 4096)
            throw new ArgumentException("Instruction text must contain 1 to 4096 characters.");

        InstructionEntry entry;
        TaskCompletionSource<InstructionEntry>? waiter = null;

        lock (Gate)
        {
            var now = DateTimeOffset.Now;
            while (mode == ChatMode.External && Waiters.First is not null)
            {
                var candidate = Waiters.First.Value;
                Waiters.RemoveFirst();
                if (!candidate.Task.IsCompleted)
                {
                    waiter = candidate;
                    break;
                }
            }

            entry = new InstructionEntry(
                Guid.NewGuid(),
                trimmed,
                now,
                context,
                waiter is not null ? InstructionStatus.Received : InstructionStatus.Pending,
                UpdatedAt: waiter is not null ? now : null, Mode: mode);

            Entries.Add(entry);
            TrimHistoryLocked();
            if (mode != ChatMode.External) CliChat.Schedule(entry);
        }

        waiter?.TrySetResult(entry);
        NotifyChanged();
        return entry;
    }

    public static async Task<InstructionEntry?> WaitForNextAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        TaskCompletionSource<InstructionEntry>? tcs = null;
        LinkedListNode<TaskCompletionSource<InstructionEntry>>? node = null;

        lock (Gate)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Mode == ChatMode.External && Entries[i].Status == InstructionStatus.Pending)
                {
                    var claimed = Entries[i] with
                    {
                        Status = InstructionStatus.Received,
                        UpdatedAt = DateTimeOffset.Now
                    };
                    Entries[i] = claimed;
                    NotifyChangedAfterUnlock();
                    return claimed;
                }
            }

            if (timeout <= TimeSpan.Zero)
                return null;

            tcs = new TaskCompletionSource<InstructionEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
            node = Waiters.AddLast(tcs);
        }

        NotifyChanged();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        try
        {
            using var registration = linked.Token.Register(() =>
            {
                // Removal by a sender commits delivery, even at the timeout boundary.
                lock (Gate)
                {
                    if (node.List is not null)
                        tcs.TrySetCanceled(linked.Token);
                }
            });
            return await tcs.Task;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            bool removed;
            lock (Gate)
            {
                removed = node.List is not null;
                if (removed)
                    Waiters.Remove(node);
            }
            if (removed)
                NotifyChanged();
        }
    }

    internal static bool ClaimCli(Guid id)
    {
        lock (Gate)
        {
            int index = Entries.FindIndex(e => e.Id == id && e.Mode != ChatMode.External && e.Status == InstructionStatus.Pending);
            if (index < 0) return false;
            Entries[index] = Entries[index] with { Status = InstructionStatus.Received, UpdatedAt = DateTimeOffset.Now };
        }
        NotifyChanged();
        return true;
    }

    public static InstructionEntry Reply(Guid id, string message, string? status, bool cli = false)
    {
        if (string.IsNullOrWhiteSpace(message) || (!cli && message.Length > 4096))
            throw new ArgumentException("Reply text must contain 1 to 4096 characters.");

        var nextStatus = InstructionEntry.ParseReplyStatus(status);
        InstructionEntry updated;

        lock (Gate)
        {
            int index = Entries.FindIndex(e => e.Id == id);
            if (index < 0 || cli != (Entries[index].Mode != ChatMode.External))
                throw new ArgumentException($"Instruction '{id}' was not found.");

            if (Entries[index].Status is not (InstructionStatus.Received or InstructionStatus.InProgress))
                throw new InvalidOperationException("Only claimed instructions can receive replies.");

            updated = Entries[index] with
            {
                Status = nextStatus,
                Reply = message.Trim(),
                UpdatedAt = DateTimeOffset.Now
            };
            Entries[index] = updated;
        }

        NotifyChanged();
        return updated;
    }

    public static void Requeue(Guid id)
    {
        InstructionEntry? entryToDispatch = null;
        TaskCompletionSource<InstructionEntry>? waiter = null;

        lock (Gate)
        {
            int index = Entries.FindIndex(e => e.Id == id);
            if (index < 0 || Entries[index].Status != InstructionStatus.Received)
                return;

            while (Waiters.First is not null)
            {
                var candidate = Waiters.First.Value;
                Waiters.RemoveFirst();
                if (!candidate.Task.IsCompleted)
                {
                    waiter = candidate;
                    break;
                }
            }

            var updated = Entries[index] with
            {
                Status = waiter is not null ? InstructionStatus.Received : InstructionStatus.Pending,
                UpdatedAt = DateTimeOffset.Now
            };
            Entries[index] = updated;
            if (waiter is not null)
                entryToDispatch = updated;
        }

        if (waiter is not null && entryToDispatch is not null)
            waiter.TrySetResult(entryToDispatch);
        NotifyChanged();
    }

    public static bool Cancel(Guid id)
    {
        lock (Gate)
        {
            int index = Entries.FindIndex(e => e.Id == id);
            if (index < 0 || Entries[index].Status != InstructionStatus.Pending)
                return false;

            Entries[index] = Entries[index] with
            {
                Status = InstructionStatus.Cancelled,
                UpdatedAt = DateTimeOffset.Now
            };
        }

        NotifyChanged();
        return true;
    }

    public static int CancelPendingCli()
    {
        int count = 0;
        lock (Gate)
        {
            var now = DateTimeOffset.Now;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Mode != ChatMode.External && Entries[i].Status == InstructionStatus.Pending)
                {
                    Entries[i] = Entries[i] with
                    {
                        Status = InstructionStatus.Cancelled,
                        UpdatedAt = now
                    };
                    count++;
                }
            }
        }

        if (count > 0)
            NotifyChanged();
        return count;
    }

    public static void ClearFinished()
    {
        bool changed;
        lock (Gate)
        {
            int before = Entries.Count;
            Entries.RemoveAll(e => e.Status is InstructionStatus.Completed or InstructionStatus.Failed or InstructionStatus.Cancelled);
            changed = Entries.Count != before;
        }

        if (changed)
            NotifyChanged();
    }

    public static InstructionEntry[] Snapshot(bool pendingOnly = false, bool externalOnly = false)
    {
        lock (Gate)
        {
            return pendingOnly
                ? Entries.Where(e => e.Mode == ChatMode.External && e.Status == InstructionStatus.Pending).ToArray()
                : Entries.Where(e => !externalOnly || e.Mode == ChatMode.External).ToArray();
        }
    }

    private static void TrimHistoryLocked()
    {
        while (Entries.Count > MaxEntries)
        {
            int removable = Entries.FindIndex(e =>
                e.Status is InstructionStatus.Completed or InstructionStatus.Failed or InstructionStatus.Cancelled);
            if (removable < 0)
                break;
            Entries.RemoveAt(removable);
        }
    }

    private static void NotifyChangedAfterUnlock() => _ = Task.Run(NotifyChanged);

    private static void NotifyChanged()
    {
        try { StateChanged?.Invoke(); }
        catch { }
    }
}
