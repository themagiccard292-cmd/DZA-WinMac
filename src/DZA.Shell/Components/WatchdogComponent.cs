using System.Diagnostics;
using DZA.Core.Lifecycle;
using DZA.Core.Logging;

namespace DZA.Shell.Components;

/// <summary>
/// Starts the independent recovery watchdog (dza-recover.exe --watch) and waits until it reports "armed".
/// The taskbar component refuses to hide the taskbar unless <see cref="IsArmed"/> is true, so a hidden taskbar
/// is only ever possible while a separate process stands ready to restore it. The watchdog also owns the
/// emergency-restore hotkey.
/// </summary>
public sealed class WatchdogComponent(
    string emergencyChord, Action onEmergencyRequested, IDiagnosticLog log) : IShellComponent, IDisposable
{
    private static readonly TimeSpan ArmTimeout = TimeSpan.FromSeconds(8);
    private readonly int _pid = Environment.ProcessId;
    private EventWaitHandle? _armed;
    private EventWaitHandle? _stop;
    private EventWaitHandle? _emergency;
    private Process? _process;
    private Thread? _emergencyListener;
    private volatile bool _listening;

    public string Name => "Recovery watchdog";
    public bool IsCritical => false;
    public bool IsArmed => _armed is not null && _process is { HasExited: false } && _armed.WaitOne(0);

    public Task EnableAsync(CancellationToken cancellationToken)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "dza-recover.exe");
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("dza-recover.exe was not found next to the application.", exe);
        }

        // Same names as the watchdog uses; whichever process creates an event first, the other opens it.
        _armed = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DZAWinMac.WatchdogArmed.{_pid}");
        _stop = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DZAWinMac.WatchdogStop.{_pid}");
        _emergency = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\DZAWinMac.Emergency.{_pid}");
        _armed.Reset();
        _stop.Reset();

        _process = Process.Start(new ProcessStartInfo(exe)
        {
            ArgumentList = { "--watch", _pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "--emergency", emergencyChord },
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("The recovery watchdog could not be started.");

        if (!_armed.WaitOne(ArmTimeout))
        {
            Stop();
            throw new TimeoutException("The recovery watchdog did not report ready in time.");
        }

        _listening = true;
        _emergencyListener = new Thread(() =>
        {
            while (_listening)
            {
                try
                {
                    if (_emergency!.WaitOne(500) && _listening)
                    {
                        onEmergencyRequested();
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }) { IsBackground = true, Name = "DZA.EmergencyListener" };
        _emergencyListener.Start();
        log.Info("watchdog", $"Watchdog armed (pid {_process.Id}).");
        return Task.CompletedTask;
    }

    public Task DisableAsync(CancellationToken cancellationToken)
    {
        Stop();
        return Task.CompletedTask;
    }

    public void Dispose() => Stop();

    private void Stop()
    {
        _listening = false;
        try
        {
            _stop?.Set();
            if (_process is { HasExited: false } p && !p.WaitForExit(3000))
            {
                log.Warn("watchdog", "Watchdog did not exit on request; ending it.");
                p.Kill();
            }
        }
        catch (Exception ex)
        {
            log.Warn("watchdog", "Error while stopping the watchdog.", ex);
        }
        _emergencyListener?.Join(1000);
        _emergencyListener = null;
        _process?.Dispose();
        _process = null;
        _armed?.Dispose();
        _stop?.Dispose();
        _emergency?.Dispose();
        _armed = _stop = _emergency = null;
    }
}
