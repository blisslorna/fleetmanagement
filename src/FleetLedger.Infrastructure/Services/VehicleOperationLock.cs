using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FleetLedger.Infrastructure.Services;

/// <summary>
/// Re-entrant async per-vehicle lock to serialize allocation and prepayment operations
/// for the same vehicle without deadlocking when services compose within the same async flow.
/// </summary>
internal static class VehicleOperationLock
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> Locks = new();
    private static readonly AsyncLocal<DepthHolder?> ReentrancyDepth = new();

    private sealed class DepthHolder
    {
        public readonly Dictionary<int, int> Depths = new();
    }

    public static Task<IDisposable> AcquireAsync(int vehicleId, CancellationToken cancellationToken = default)
    {
        // Initialize holder synchronously in the caller's ExecutionContext before any async state machine.
        var holder = ReentrancyDepth.Value;
        if (holder == null)
        {
            holder = new DepthHolder();
            ReentrancyDepth.Value = holder;
        }

        if (holder.Depths.TryGetValue(vehicleId, out int currentDepth) && currentDepth > 0)
        {
            holder.Depths[vehicleId] = currentDepth + 1;
            return Task.FromResult<IDisposable>(new Releaser(vehicleId, holder, acquiredSemaphore: false));
        }

        var semaphore = Locks.GetOrAdd(vehicleId, _ => new SemaphoreSlim(1, 1));
        return WaitAndAcquireAsync(semaphore, holder, vehicleId, cancellationToken);
    }

    private static async Task<IDisposable> WaitAndAcquireAsync(
        SemaphoreSlim semaphore,
        DepthHolder holder,
        int vehicleId,
        CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        holder.Depths[vehicleId] = 1;
        return new Releaser(vehicleId, holder, acquiredSemaphore: true);
    }

    private sealed class Releaser(int vehicleId, DepthHolder holder, bool acquiredSemaphore) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (holder.Depths.TryGetValue(vehicleId, out int depth))
            {
                if (depth <= 1)
                {
                    holder.Depths.Remove(vehicleId);
                }
                else
                {
                    holder.Depths[vehicleId] = depth - 1;
                }
            }

            if (acquiredSemaphore && Locks.TryGetValue(vehicleId, out var semaphore))
            {
                semaphore.Release();
            }
        }
    }
}
