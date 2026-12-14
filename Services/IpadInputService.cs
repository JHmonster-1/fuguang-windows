using System.Windows.Threading;
using Microsoft.Win32;
using UniversalControl.App;
using UniversalControl.Core;
using UniversalControl.Windows;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Jiyong.Spike.Services;

internal sealed class IpadInputService : IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<ShortcutBinding, bool> _isLauncherShortcut;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private bool _disposed;
    private bool _discoveringPairedPeers;
    private long _nextPairedDiscovery;

    internal sealed record PairedPeer(string Id, string Name);
    internal IReadOnlyList<PairedPeer> PairedPeers { get; private set; } = [];

    internal BridgeController? Controller { get; private set; }
    internal event Action? Changed;

    internal IpadInputService(Dispatcher dispatcher, Func<ShortcutBinding, bool> isLauncherShortcut)
    {
        _dispatcher = dispatcher;
        _isLauncherShortcut = isLauncherShortcut;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, Tick, dispatcher);
        _timer.Stop();
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
    }

    internal async Task<string> CheckAdapterAsync()
    {
        L.SetLanguage("zh-Hans");
        var result = await BleHidTransport.ProbeAsync();
        DiagnosticLog.Write($"iPad 蓝牙检查：系统 {result.OS}，BLE {result.LowEnergy}，Peripheral {result.Peripheral}，错误 {result.Error ?? "无"}。");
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
                var conflict = new[] { controller.Settings.ActivateShortcut, controller.Settings.ReturnShortcut }
                    .FirstOrDefault(_isLauncherShortcut);
                if (conflict is not null)
                {
                    throw new InvalidOperationException($"{conflict} 已绑定到即用面板。请先在面板更换该绑定，再开始配对。");
                }

                // Keyboard and mouse do not depend on Windows' experimental touchpad capture.
                controller.Save(controller.Settings with { CaptureTouchpad = false, AutoCheckUpdates = false });
                await controller.StartAsync();
                _timer.Start();
                _nextPairedDiscovery = 0;
                _ = DiscoverPairedPeersAsync();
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
        if (Controller is not { } controller || string.Equals(controller.SelectedPeerId, id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        controller.Router.GoLocal();
        controller.SelectedPeerId = id;
        OnChanged();
    }

    internal Task SwitchAsync() => Controller?.SwitchRemoteAsync() ?? Task.CompletedTask;

    internal async Task RefreshDevicesAsync()
    {
        await DiscoverPairedPeersAsync();
        if (Controller is { } controller)
        {
            await controller.Transport.RefreshPeersAsync(wait: true);
            OnChanged();
        }
    }

    private async Task DiscoverPairedPeersAsync()
    {
        if (_disposed || _discoveringPairedPeers || Controller is not { } controller)
        {
            return;
        }

        _discoveringPairedPeers = true;
        _nextPairedDiscovery = Environment.TickCount64 + (controller.Transport.Peers().Any(peer => peer.Ready) ? 30000 : 8000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            // Read paired devices from Windows. Only the live GATT transport can mark a device ready.
            var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var devices = await DeviceInformation.FindAllAsync(selector, Array.Empty<string>(),
                DeviceInformationKind.AssociationEndpoint).AsTask(timeout.Token);
            if (Controller == controller && !_disposed)
            {
                PairedPeers = devices
                    .Where(device => !string.IsNullOrWhiteSpace(device.Name))
                    .Select(device => new PairedPeer(device.Id, device.Name))
                    .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
                OnChanged();
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"读取已配对蓝牙设备失败：{error.GetType().Name}。");
        }
        finally
        {
            _discoveringPairedPeers = false;
        }
    }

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
            PairedPeers = [];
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
                if (Environment.TickCount64 >= _nextPairedDiscovery)
                {
                    _ = DiscoverPairedPeersAsync();
                }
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
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        await StopAsync();
    }
}
