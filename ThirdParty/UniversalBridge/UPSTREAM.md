# Universal Bridge input components

Vendored from [ghbj63/universal-bridge-we](https://github.com/ghbj63/universal-bridge-we/tree/be36f00a02cd5886367fa6fbe6022fab742f7e4d) under its MIT license. The Core and Windows projects and the App controller are included for Bluetooth HID and input capture. The standalone app, updater and clipboard bridge are omitted.

The local controller project is a library so 即用 can own its UI and lifecycle.

The vendored projects use the same Windows API analyzer baseline as 即用 to allow experimental Windows 10 keyboard and mouse testing. The touchpad gesture APIs retain their upstream build checks.
On Windows 10, mouse reports use the existing 8 ms local batching fallback because the Bluetooth connection-interval API requires Windows 11.
