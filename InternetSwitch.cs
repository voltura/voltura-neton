namespace Voltura.NetOn;

internal sealed class InternetSwitch(IAdapterService service, AppSettings preferences, Action save)
{
    internal async Task<List<Adapter>> SetEnabledAsync(bool enabled, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (service.ChangePending)
            throw new InvalidOperationException("Windows is still changing network connections. Refresh and try again.");
        using var operation = BeginChange();
        preferences.Normalize();
        if (preferences.RecoveryClearPending)
        {
            // ON already succeeded. Retrying that save must never re-enable a
            // connection the user has since disabled outside NetOn.
            preferences.EnsureRecoveryCurrent(forSave: true);
            PersistRecovery([], keepRetry: true);
            token.ThrowIfCancellationRequested();
            if (enabled) return await ReadWithRetryAsync(token);
        }
        bool restoring = enabled && preferences.RestoreAdapterIds.Count != 0;
        List<Adapter> before;
        try { before = restoring ? await service.ReadAsync(token) : await ReadWithRetryAsync(token); }
        catch (Exception ex) when (restoring && IsAdapterError(ex))
        {
            // Disabled interfaces may disappear from discovery. The saved GUIDs are
            // sufficient to request ON, but a fresh read must still confirm it.
            before = [];
        }
        token.ThrowIfCancellationRequested();
        // Another Windows session can finish its own switch during a slow read.
        preferences.EnsureRecoveryCurrent(forSave: !enabled);
        if (!restoring && before.Any(a => a.IncompleteInventory))
            throw new InvalidOperationException("Windows returned an incomplete adapter list. Refresh before switching.");
        if (enabled && preferences.OffRequested && !restoring)
            throw new InvalidOperationException("NetOn could not identify the previous connections. Enable the connections you need in Windows network settings.");
        if (before.Count == 0 && !restoring)
            throw new InvalidOperationException($"No network adapters were found. Connect an adapter and refresh before trying {(enabled ? "ON" : "OFF")} again.");
        if (enabled && !restoring && before.Any(a => a.Enabled)) return before;
        if (!enabled && before.All(a => a.Disabled)) return before;

        var required = restoring ? preferences.RestoreAdapterIds.ToList()
            : before.Where(a => enabled ? a.Disabled : a.Enabled).Select(a => a.Id).Distinct().ToList();
        if (required.Count == 0 || required.Contains(Guid.Empty) ||
            (enabled && !restoring && before.Any(a => !a.Known)))
            throw new InvalidOperationException("Windows could not identify the adapter state. Refresh and try again.");

        // Never restart a connection that is already back on. Preserve unknown
        // states for a retry, but attempt missing saved GUIDs via the adapter service.
        var targets = restoring ? required.Except(before.Where(a => !a.Disabled).Select(a => a.Id)).ToList() : required;
        if (!enabled) RememberBeforeOff(targets, token);

        Exception? failure = null;
        var after = before;
        if (targets.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            try { await service.SetEnabledAsync(targets, enabled, token); }
            catch (Exception ex) when (IsAdapterError(ex)) { failure = ex; }
            token.ThrowIfCancellationRequested();
            try { after = await ReadWithRetryAsync(token); }
            catch (Exception ex) when (IsAdapterError(ex))
            {
                token.ThrowIfCancellationRequested();
                // A first ON has no saved list. Losing discovery after a partial
                // change would otherwise prevent a retry for the remaining adapters.
                if (enabled && !restoring) PersistRecovery(required, keepRetry: true);
                if (failure is not null) throw Incomplete($"Windows could not verify the adapter state. {ex.Message}");
                throw;
            }
            token.ThrowIfCancellationRequested();
        }

        if (enabled)
        {
            // A batch can partly succeed even when Windows reports an error.
            // Keep only the outstanding IDs so a retry never undoes a later manual change.
            var pending = required.Except(after.Where(a => a.Enabled).Select(a => a.Id)).ToList();
            if (!preferences.RestoreAdapterIds.SequenceEqual(pending) || preferences.RecoverySavePending)
                PersistRecovery(pending, keepRetry: true);
            if (after.Any(a => !a.Known && pending.Contains(a.Id)))
                throw Incomplete("Windows has not reported the state of all previous connections. Refresh and try ON again.");
            if (pending.Count != 0)
                throw Incomplete("Windows has not confirmed that all connections were restored. Reconnect any missing adapters and try ON again.");
        }
        else if (after.Any(a => a.IncompleteInventory))
            throw Incomplete("Windows returned an incomplete adapter list and could not confirm OFF. Refresh or use ON to restore connections.");
        else if (after.FirstOrDefault(a => a.Enabled && !required.Contains(a.Id)) is { } newcomer)
            throw Incomplete($"{newcomer.Name} became active during the switch. Internet is not OFF. Check your connections and try OFF again.");
        else if (after.Any(a => a.Enabled))
            throw Incomplete("Some adapters are still enabled. Internet is not OFF. Try OFF again or use ON to restore connections.");
        else if (after.Any(a => !a.Disabled) || required.Except(after.Select(a => a.Id)).Any())
            throw Incomplete("Windows could not confirm that all adapters are disabled. Refresh or use ON to restore connections.");
        return after;

        InvalidOperationException Incomplete(string message) =>
            new(failure == null ? message : $"{message}{Environment.NewLine}{failure.Message}", failure);
    }

    // Machine-wide adapters can be changed by different Windows logon sessions.
    // Hold a named handle for the entire transaction, including recovery writes.
    // Ownership follows the handle across awaits and ends on close or process exit.
    private EventWaitHandle BeginChange()
    {
        try
        {
            var handle = new EventWaitHandle(false, EventResetMode.AutoReset, service.SwitchScope, out bool created);
            if (created) return handle;
            handle.Dispose();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException
            or System.Security.SecurityException or ArgumentException)
        {
            throw new InvalidOperationException("Windows could not coordinate the switch with other NetOn sessions. Close other copies and try again.", ex);
        }
        throw new InvalidOperationException("Another NetOn session is still changing network connections. Refresh and try again.");
    }

    private static bool IsAdapterError(Exception ex) => ex is IOException || WindowsAdapterProvider.IsProviderError(ex);

    private async Task<List<Adapter>> ReadWithRetryAsync(CancellationToken token)
    {
        // A driver re-enumerating on resume can lose a single inventory. Repeat
        // only the read, never the command, and do not extend a Windows timeout.
        try
        {
            var rows = await service.ReadAsync(token);
            if (rows.Count != 0 && !rows.Any(a => a.IncompleteInventory)) return rows;
        }
        catch (Exception ex) when (Transient(ex)) { }
        await Task.Delay(150, token);
        return await service.ReadAsync(token);

        static bool Transient(Exception ex) => ex is IOException or System.ComponentModel.Win32Exception or
            System.Runtime.InteropServices.COMException or System.Management.ManagementException ||
            ex is InvalidOperationException { InnerException: { } inner } && Transient(inner);
    }

    private void RememberBeforeOff(List<Guid> targets, CancellationToken token)
    {
        var previous = preferences.RestoreAdapterIds;
        bool previousOff = preferences.OffRequested;
        var restore = previous.Union(targets).ToList();
        if (!preferences.RecoverySavePending && restore.Count == previous.Count) return;
        PersistRecovery(restore);
        // No driver call has started yet, so a canceled write-ahead record can
        // safely be reverted. Once switching begins we must always keep it.
        if (token.IsCancellationRequested) PersistRecovery(previous, previousOff);
    }

    private void PersistRecovery(List<Guid> ids, bool? offRequested = null, bool keepRetry = false)
    {
        var previousIds = preferences.RestoreAdapterIds;
        bool previousOff = preferences.OffRequested;
        preferences.RestoreAdapterIds = ids;
        preferences.OffRequested = offRequested ?? ids.Count != 0;
        try { save(); preferences.RecoverySavePending = false; }
        catch
        {
            // A verified ON may leave no targets. Preserve that result too,
            // even if the disk still contains the original OFF record.
            if (keepRetry) preferences.RecoverySavePending = true;
            else
            {
                preferences.RestoreAdapterIds = previousIds;
                preferences.OffRequested = previousOff;
            }
            throw;
        }
    }
}
