using System.Windows.Threading;
using Microsoft.Win32;
using UniversalControl.App;
using UniversalControl.Core;
using UniversalControl.Windows;

namespace Jiyong.Spike.Services;

internal sealed class IpadInputService : IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private bool _disposed;

    internal static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    internal BridgeController? Controller { get; private set; }
    internal event Action? Changed;

    internal IpadInputService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, Tick, dispatcher);
        _timer.Stop();
        if (IsSupported)
        {
            SystemEvents.SessionSwitch += SessionChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        }
    }

    internal async Task<string> CheckAdapterAsync()
    {
        if (!IsSupported)
        {
            return "需要 Windows 11 x64。";
        }

        var result = await BleHidTransport.ProbeAsync();
        if (!result.AdapterFound)
        {
            return "没有找到可用的蓝牙适配器。请打开 Windows 蓝牙后重试。";
        }
        return result.LowEnergy && result.Peripheral
            ? "蓝牙适配器支持 BLE Peripheral，可以开始配对。"
            : "当前蓝牙适配器或驱动不支持 BLE Peripheral，无法向 iPad 提供键鼠输入。";
    }

    internal async Task StartAsync()
    {
        if (!IsSupported)
        {
            throw new NotSupportedException("需要 Windows 11 x64。");
        }

        await _operations.WaitAsync();
        try
        {
            if (_disposed || Controller is not null)
            {
                return;
            }

            L.SetLanguage("zh-Hans");
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JiyongSpike", "IpadInput");
            var controller = new BridgeController(directory, smokeMode: false);
            Controller = controller;
            controller.Changed += OnChanged;
            try
            {
                // Keyboard and mouse do not depend on Windows' experimental touchpad capture.
                controller.Save(controller.Settings with { CaptureTouchpad = false, AutoCheckUpdates = false });
                await controller.StartAsync();
                _timer.Start();
            }
            catch
            {
                await StopCoreAsync();
                throw;
            }
        }
        finally
        {
            _operations.Release();
            OnChanged();
        }
    }

    internal void SelectPeer(string? id)
    {
        if (Controller is not { } controller || controller.SelectedPeerId == id)
        {
            return;
        }

        controller.Router.GoLocal();
        controller.SelectedPeerId = id;
        OnChanged();
    }

    internal Task SwitchAsync() => Controller?.SwitchRemoteAsync() ?? Task.CompletedTask;

    internal async Task StopAsync()
    {
        await _operations.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _operations.Release();
            OnChanged();
        }
    }

    private async Task StopCoreAsync()
    {
        _timer.Stop();
        if (Controller is { } controller)
        {
            Controller = null;
            controller.Changed -= OnChanged;
            controller.Router.GoLocal();
            await controller.DisposeAsync();
        }
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (!_operations.Wait(0))
        {
            return;
        }
        try
        {
            if (Controller is { } controller)
            {
                await controller.TickAsync();
            }
        }
        catch (Exception error)
        {
            Controller?.NotifyError(error);
        }
        finally
        {
            _operations.Release();
            OnChanged();
        }
    }

    private void SessionChanged(object sender, SessionSwitchEventArgs e) => ReturnToWindows();

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            ReturnToWindows();
        }
    }

    private void DisplaysChanged(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(() => Controller?.RefreshDisplays(), DispatcherPriority.Send);

    private void ReturnToWindows() =>
        _dispatcher.BeginInvoke(() => Controller?.Router.GoLocal(), DispatcherPriority.Send);

    private void OnChanged() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (IsSupported)
        {
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        }
        await StopAsync();
    }
}
