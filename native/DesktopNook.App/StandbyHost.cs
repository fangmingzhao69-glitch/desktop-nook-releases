using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DesktopNook.Core;

namespace DesktopNook.App;

// A parked or quiet panel hands its shell entry points to a smaller process.
// Only the holder of the existing single-instance mutex may open the store.
internal static class StandbyHost
{
    private const string Ticket = "DESKTOPNOOK_STANDBY_TICKET";
    private const string State = "DESKTOPNOOK_STANDBY_STATE";
    internal sealed record PanelInput(uint Message, double X, double Y, nint Value, string? ItemId, int Width, int Height);
    internal static PanelInput? Input { get; set; }
    internal static Exception? LaunchFailure { get; set; }
    private static StandbyWindow? _cover;
    internal static bool HasCover => _cover is not null;
    internal static void FinishReplacement()
    {
        var cover = _cover;
        _cover = null;
        cover?.ReleaseReplacement();
    }
    private static Mutex? Ownership { get; set; }
    private static TaskbarAppearanceSession? Appearance { get; set; }
    internal static bool Resuming { get; private set; }
    internal static bool OpenSettingsOnWake { get; private set; }
    internal static string? Category { get; private set; }
    internal static double Offset { get; private set; }
    private static bool _wake;
    private static Action? _requestRuntime;
    private static TaskCompletionSource? _runtimeReady;
    internal static bool StartMinimized => _runtimeReady is not null && !_wake;

    // Native Explorer previews normally need no WPF resources. A missing native
    // preview can request the regular popup while the main panel stays hidden.
    internal static Task EnsurePreviewRuntimeAsync()
    {
        if (_requestRuntime is null) return Task.CompletedTask;
        _runtimeReady ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        _requestRuntime();
        return _runtimeReady.Task;
    }

    internal static void PanelReady()
    {
        _requestRuntime = null;
        _runtimeReady?.TrySetResult();
        _runtimeReady = null;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // The recovery watcher needs no XAML resources or panel renderer.
        if (args is ["--watch-native-taskbar-shape", string key, string pid, string start])
        {
            Environment.ExitCode = int.TryParse(pid, out int owner) && long.TryParse(start, out long created)
                ? NativeTaskbarShape.RunGuard(key, owner, created) : 64;
            return;
        }
        string? ticket = Environment.GetEnvironmentVariable(Ticket);
        string? state = Environment.GetEnvironmentVariable(State);
        Environment.SetEnvironmentVariable(Ticket, null);
        Environment.SetEnvironmentVariable(State, null);
        if (ticket is null || state is null || !Guid.TryParseExact(ticket, "N", out _))
        {
            App.Main();
            return;
        }

        try
        {
            bool wake;
            try { wake = WaitForWake(ticket, state, args); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException
                or System.ComponentModel.Win32Exception or COMException)
            {
                // Before handoff the original window still owns the session.
                wake = Ownership is not null;
            }
            if (wake)
            {
                Resuming = true;
                App.Main();
            }
        }
        finally
        {
            FinishReplacement();
            Appearance?.Stop();
            Ownership?.ReleaseMutex();
            Ownership?.Dispose();
        }
    }

    internal static Mutex? TakeOwnership()
    {
        var mutex = Ownership;
        Ownership = null;
        return mutex;
    }

    internal static TaskbarAppearanceSession? TakeAppearance()
    {
        var session = Appearance;
        Appearance = null;
        return session;
    }

    private static string EventName(string ticket, string action) =>
        @"Local\DesktopNook-Standby-" + ticket + "-" + action;

    internal static async Task<bool> PrepareAsync(string? category, double offset, string? icon, string? frameName, bool visible, Func<bool> canCommit)
    {
        string ticket = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(ticket, "ready"));
        using var commit = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(ticket, "commit"));
        using var cancel = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(ticket, "cancel"));
        var launch = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (App.IsSandbox)
        {
            launch.ArgumentList.Add("--sandbox");
            launch.ArgumentList.Add(App.SandboxRoot!);
            launch.ArgumentList.Add("--standby-test");
            if (Environment.GetCommandLineArgs().Contains("--fast-standby"))
                launch.ArgumentList.Add("--fast-standby");
        }
        launch.Environment[Ticket] = ticket;
        launch.Environment[State] = string.Join('\n', offset.ToString("R", CultureInfo.InvariantCulture),
            App.Options.CloseEndsProcess, icon, frameName, visible, category);
        using var child = Process.Start(launch);
        if (child is null) return false;
        bool confirmed = false;
        try
        {
            if (!await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(8))) || child.HasExited || !canCommit())
                return false;
            confirmed = commit.Set();
            return confirmed;
        }
        finally { if (!confirmed) cancel.Set(); }
    }

    private static bool WaitForWake(string ticket, string state, string[] args)
    {
        string? sandbox = args is ["--sandbox", string path, "--standby-test", ..] ? Path.GetFullPath(path) : null;
        if (args.Length != 0 && (sandbox is null || args.Length > 4 ||
            (args.Length == 4 && args[3] != "--fast-standby"))) return false;
        string root = sandbox ?? DataPaths.InstallationRoot;
        string signature = DataPaths.Signature(sandbox ?? DataPaths.LegacyRoot);
        string[] parts = state.Split('\n', 6);
        if (parts.Length != 6 || !double.TryParse(parts[0], CultureInfo.InvariantCulture, out double offset)) return false;
        Offset = offset;
        Category = string.IsNullOrEmpty(parts[5]) ? null : parts[5];
        using var ready = EventWaitHandle.OpenExisting(EventName(ticket, "ready"));
        using var commit = EventWaitHandle.OpenExisting(EventName(ticket, "commit"));
        using var cancel = EventWaitHandle.OpenExisting(EventName(ticket, "cancel"));
        using var activate = EventWaitHandle.OpenExisting(@"Local\DesktopNook-Activate-" + signature);
        using var stop = EventWaitHandle.OpenExisting(@"Local\DesktopNook-Stop-" + signature);
        // Hold the same kernel objects across the transition. A second launch
        // still signals the owner instead of opening another writable store.
        var mutex = Mutex.OpenExisting(@"Local\DesktopNook-" + signature);
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var launcher = LauncherFrame.Open(parts[3], sandbox is null ? root : Path.Combine(root, "Data"));
        using var source = new StandbyWindow(sandbox, parts[2], parts[1] == bool.TrueString);
        source.SetPanel(launcher);
        ready.Set();
        if (WaitHandle.WaitAny([cancel, commit], TimeSpan.FromSeconds(15)) != 1)
        {
            mutex.Dispose();
            return false;
        }
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { }
        Ownership = mutex;
        File.WriteAllLines(Path.Combine(root, "instance.pid"), [Environment.ProcessId.ToString(), Environment.ProcessPath!]);

        var frame = new DispatcherFrame();
        bool starting = true, exiting = false;
        void Finish()
        {
            if (!starting && (exiting || _wake || _runtimeReady is not null)) frame.Continue = false;
        }
        void Wake() { _wake = true; Finish(); }
        void Quit() { exiting = true; Finish(); }
        _requestRuntime = Finish;
        source.Show(Wake, () => { OpenSettingsOnWake = true; Wake(); }, Quit);
        if (parts[4] == bool.TrueString) source.Toggle();
        var wakeRegistration = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => dispatcher.BeginInvoke(() => { if (frame.Continue) source.Toggle(); }), null, Timeout.Infinite, false);
        var stopRegistration = ThreadPool.RegisterWaitForSingleObject(stop,
            (_, _) => dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, true);
        try
        {
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    string directory = sandbox is null ? root : Path.Combine(root, "Data");
                    var store = new TaskbarAppearanceStore(directory);
                    var backend = new NativeTaskbarBackend(store.DirectoryPath, sandbox is not null, dryRun: sandbox is not null);
                    var session = new TaskbarAppearanceSession(store, backend);
                    if (session.Saved.UsesComponent)
                    {
                        await session.StartSavedAsync();
                        Appearance = session;
                    }
                }
                catch (Exception)
                {
                    // Leave the tray and taskbar button active. Normal startup
                    // retries the connection and reports any error on next wake.
                    Appearance = null;
                }
                finally { starting = false; Finish(); }
            }, DispatcherPriority.Send);
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            wakeRegistration.Unregister(null);
            stopRegistration.Unregister(null);
        }
        bool resume = !exiting && !stop.WaitOne(0);
        if (resume && source.Expanded)
        {
            _wake = true;
            source.AwaitReplacement();
            _cover = source;
        }
        return resume;
    }

}

public partial class MainWindow
{
    private readonly DispatcherTimer _standbyTimer = new(DispatcherPriority.ApplicationIdle);
    private bool _preparingStandby;
    private readonly DispatcherTimer _quietPanel = new(DispatcherPriority.ApplicationIdle)
    {
        Interval = TimeSpan.FromSeconds(15)
    };

    private long _lastInput;
    private void RestartQuietInterval()
    {
        _lastInput++;
        _quietPanel.Stop();
        if (WindowState == WindowState.Normal && CanCacheLauncher)
            _quietPanel.Start();
    }

    private bool CanCompactPanel() =>
        IsActive && WindowState == WindowState.Normal && !_shutter.Active && !PresentationPending &&
        !_restoringStandby && !_resizing && !_notesSplitting && !_showNotesArchive &&
        _latestRelease is null &&
        !IsMouseCaptureWithin && !_notesSearchLayer.IsKeyboardFocusWithin &&
        System.Windows.Input.Mouse.Captured is null &&
        System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase &&
        !_notesScroll.IsKeyboardFocusWithin && CanCacheLauncher;

    private bool EligibleForTransfer(bool visible) =>
        (visible ? CanCompactPanel() : WindowState == WindowState.Minimized && ContentParked) &&
        !_hidePending && !_allowExit &&
        !_closePending && !_dragging && _interactions == 0 && _menus == 0 && !_onlineBusy &&
        !_storageMoving && !_notesDirty && !_notesComposing && _notesWrite is null &&
        !_startingTaskbarAppearance && _taskbarAppearance?.HasPreview != true &&
        BilliardsController.Current?.Running != true && Application.Current.Windows.Count == 1;

    private void ScheduleStandby()
    {
        var arguments = Environment.GetCommandLineArgs();
        if (App.IsSandbox && (!arguments.Contains("--standby-test") || arguments.Contains("--data-root"))) return;
        bool accelerated = App.IsSandbox && arguments.Contains("--fast-standby");
        _standbyTimer.Interval = TimeSpan.FromSeconds(accelerated ? 5 : 85);
        _standbyTimer.Start();
    }

    private async void EnterStandby(object? sender, EventArgs args)
    {
        bool visible = ReferenceEquals(sender, _quietPanel);
        if (_preparingStandby || !EligibleForTransfer(visible)) return;
        if (!App.IsSandbox && !string.Equals(Path.GetFullPath(Store.DataDirectory), Path.GetFullPath(DataPaths.InstallationRoot),
            StringComparison.OrdinalIgnoreCase)) return;
        _preparingStandby = true;
        try
        {
            if (visible)
            {
                RememberPanelLocation();
                PrepareLauncherFrame();
                if (_launcherFrame is null) return;
            }
            var previousInput = _lastInput;
            var icon = ShellIconLocation?.EndsWith(",0", StringComparison.Ordinal) == true ? ShellIconLocation[..^2] : null;
            bool ready = await StandbyHost.PrepareAsync(_activeCategory, IconsScroll.VerticalOffset, icon, _launcherFrame?.Name, visible,
                () => _lastInput == previousInput && EligibleForTransfer(visible) &&
                    (!visible || _launcherFrame?.Current == true) && StopTaskbarAppearance());
            if (!ready) return;
            _standbyTimer.Stop();
            _allowExit = true;
            Application.Current.Shutdown();
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            SetStatus("待机准备失败，将保持当前窗口。");
        }
        finally
        {
            _preparingStandby = false;
            if (visible)
            {
                _launcherFrame?.Dispose();
                _launcherFrame = null;
            }
        }
    }
}
