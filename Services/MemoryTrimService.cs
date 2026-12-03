using System.Diagnostics;

namespace CryoFile.Services;

/// <summary>
/// Coalesces working-set trims into a single off-UI compacting GC + EmptyWorkingSet pass
/// once startup or UI interaction bursts settle, keeping CryoFile's memory footprint minimal.
/// </summary>
public sealed class MemoryTrimService
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan LoadedDelay = TimeSpan.FromSeconds(3.0);
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(2.5);
    public static readonly TimeSpan InteractionCooldown = TimeSpan.FromMilliseconds(1200);
    public static readonly TimeSpan MinDeactivatedInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan IdleMonitorInterval = TimeSpan.FromMinutes(3);
    public const long IdleWorkingSetThresholdBytes = 18L * 1024L * 1024L;

    private static MemoryTrimService? _instance;
    public static MemoryTrimService Instance => _instance ??= new MemoryTrimService();

    private readonly object _lock = new();
    private Timer? _debounceTimer;
    private Timer? _idleMonitorTimer;
    private Func<bool>? _idleCanTrimPredicate;
    private Func<long>? _idleWorkingSetProvider;
    private int _trimInFlight;
    private long _lastTrimCompletedUtcTicks;
    private long _suppressUntilUtcTicks;
    private bool _shuttingDown;
    private int _pendingGeneration;

    internal Action? TrimExecutorForTest { get; set; }
    internal int ScheduledCountForTest { get; private set; }
    internal int ExecutedCountForTest { get; private set; }

    private MemoryTrimService()
    {
    }

    public bool HasPendingTrim
    {
        get
        {
            lock (_lock)
            {
                return _debounceTimer != null;
            }
        }
    }

    /// <summary>
    /// Temporarily defers working-set trims during brief UI bursts without blocking lifetime trims.
    /// </summary>
    public void PauseForInteraction(TimeSpan? duration = null)
    {
        TimeSpan effective = duration ?? InteractionCooldown;
        if (effective <= TimeSpan.Zero)
        {
            return;
        }

        long untilTicks = DateTime.UtcNow.Add(effective).Ticks;
        while (true)
        {
            long current = Interlocked.Read(ref _suppressUntilUtcTicks);
            if (untilTicks <= current)
            {
                break;
            }

            if (Interlocked.CompareExchange(ref _suppressUntilUtcTicks, untilTicks, current) == current)
            {
                break;
            }
        }

        lock (_lock)
        {
            if (_shuttingDown || _debounceTimer == null)
            {
                return;
            }

            long remainingTicks = Interlocked.Read(ref _suppressUntilUtcTicks) - DateTime.UtcNow.Ticks;
            if (remainingTicks <= 0)
            {
                return;
            }

            TimeSpan pushedDelay = TimeSpan.FromTicks(remainingTicks) + TimeSpan.FromMilliseconds(100);
            int generation = ++_pendingGeneration;
            _debounceTimer.Dispose();
            _debounceTimer = new Timer(OnTimerElapsed, generation, pushedDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void ScheduleTrim(TimeSpan? delay = null, bool skipIfRecentlyTrimmed = false)
    {
        if (skipIfRecentlyTrimmed)
        {
            long lastTicks = Interlocked.Read(ref _lastTrimCompletedUtcTicks);
            if (lastTicks > 0 && DateTime.UtcNow.Ticks - lastTicks < MinDeactivatedInterval.Ticks)
            {
                return;
            }
        }

        TimeSpan effectiveDelay = delay ?? DefaultDelay;
        if (effectiveDelay < TimeSpan.FromMilliseconds(50))
        {
            effectiveDelay = TimeSpan.FromMilliseconds(50);
        }

        lock (_lock)
        {
            if (_shuttingDown)
            {
                return;
            }

            ScheduledCountForTest++;
            int generation = ++_pendingGeneration;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(OnTimerElapsed, generation, effectiveDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void CancelPending(bool shuttingDown = false)
    {
        Timer? timer;
        Timer? idleTimer = null;
        lock (_lock)
        {
            if (shuttingDown)
            {
                _shuttingDown = true;
                idleTimer = _idleMonitorTimer;
                _idleMonitorTimer = null;
                _idleCanTrimPredicate = null;
                _idleWorkingSetProvider = null;
            }

            _pendingGeneration++;
            timer = _debounceTimer;
            _debounceTimer = null;
        }

        timer?.Dispose();
        idleTimer?.Dispose();
    }

    public static bool ShouldTrimIdleWorkingSet(long workingSetBytes, bool isInteractive) =>
        !isInteractive && workingSetBytes > IdleWorkingSetThresholdBytes;

    public void StartIdleMonitor(Func<bool> canTrimPredicate, Func<long>? workingSetProvider = null)
    {
        lock (_lock)
        {
            if (_shuttingDown)
            {
                return;
            }

            _idleCanTrimPredicate = canTrimPredicate;
            _idleWorkingSetProvider = workingSetProvider ?? ReadCurrentProcessWorkingSetBytes;
            _idleMonitorTimer?.Dispose();
            _idleMonitorTimer = new Timer(OnIdleMonitorElapsed, null, IdleMonitorInterval, IdleMonitorInterval);
        }
    }

    internal void ResetForTest()
    {
        CancelPending(shuttingDown: false);
        Interlocked.Exchange(ref _suppressUntilUtcTicks, 0);
        Interlocked.Exchange(ref _lastTrimCompletedUtcTicks, 0);
        lock (_lock)
        {
            _shuttingDown = false;
            ScheduledCountForTest = 0;
            ExecutedCountForTest = 0;
        }

        TrimExecutorForTest = null;
    }

    private void OnIdleMonitorElapsed(object? state)
    {
        Func<bool>? predicate;
        Func<long>? wsProvider;
        lock (_lock)
        {
            if (_shuttingDown)
            {
                return;
            }

            predicate = _idleCanTrimPredicate;
            wsProvider = _idleWorkingSetProvider;
        }

        try
        {
            if (predicate == null || !predicate())
            {
                return;
            }

            long ws = wsProvider != null ? wsProvider() : ReadCurrentProcessWorkingSetBytes();
            if (ShouldTrimIdleWorkingSet(ws, isInteractive: false))
            {
                ScheduleTrim(TimeSpan.FromMilliseconds(250), skipIfRecentlyTrimmed: true);
            }
        }
        catch
        {
        }
    }

    private static long ReadCurrentProcessWorkingSetBytes()
    {
        using var proc = Process.GetCurrentProcess();
        return proc.WorkingSet64;
    }

    private void OnTimerElapsed(object? state)
    {
        int firedGeneration = state is int g ? g : -1;
        Timer? timerToDispose;

        lock (_lock)
        {
            if (_shuttingDown || firedGeneration != _pendingGeneration)
            {
                return;
            }

            timerToDispose = _debounceTimer;
            _debounceTimer = null;
        }

        timerToDispose?.Dispose();
        ExecuteTrimCore();
    }

    private void ExecuteTrimCore()
    {
        if (Volatile.Read(ref _trimInFlight) != 0 || IsShuttingDown())
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _trimInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (IsShuttingDown())
            {
                return;
            }

            long remainingTicks = Interlocked.Read(ref _suppressUntilUtcTicks) - DateTime.UtcNow.Ticks;
            if (remainingTicks > 0)
            {
                ScheduleTrim(TimeSpan.FromTicks(remainingTicks) + TimeSpan.FromMilliseconds(100));
                return;
            }

            ExecutedCountForTest++;
            Interlocked.Exchange(ref _lastTrimCompletedUtcTicks, DateTime.UtcNow.Ticks);

            Action? custom = TrimExecutorForTest;
            if (custom != null)
            {
                custom();
                return;
            }

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (IsShuttingDown())
            {
                return;
            }

            using var process = Process.GetCurrentProcess();
            NativeMethods.EmptyWorkingSet(process.Handle);
            Interlocked.Exchange(ref _lastTrimCompletedUtcTicks, DateTime.UtcNow.Ticks);
        }
        catch
        {
        }
        finally
        {
            Volatile.Write(ref _trimInFlight, 0);
        }
    }

    private bool IsShuttingDown()
    {
        lock (_lock)
        {
            return _shuttingDown;
        }
    }
}
