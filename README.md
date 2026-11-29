# LanHandoff prototype

LanHandoff is a Windows-to-Windows software KVM prototype. It lets you use one mouse and keyboard across two PCs on the same home LAN and optionally share copied text between them.

![Animated demo: the mouse cursor moves between two Windows PCs, then text copied on PC 1 is pasted on PC 2.](docs/demo.gif)

*Animated demo of mouse handoff and clipboard sharing.*

File transfer is intentionally not included in the current build.

## Important safety limits

- Use it only on a trusted LAN, with the Windows network profile set to **Private** on both PCs. A Private profile alone does not make a shared network trustworthy.
- Do not expose or forward TCP port `24800` to the internet. Do not use the prototype on public or guest Wi-Fi.
- TLS encrypts traffic, but the main PC does not verify the second PC's TLS certificate. The six-digit pairing code lets the second PC check the connecting client; it does not authenticate the second PC to the main PC. Do not rely on this prototype to protect sensitive input or clipboard data on an untrusted network.
- `Ctrl+Alt+F12` always returns control to the primary PC.
- The shared clipboard supports text only, up to 512 KB. Images and rich formatting are not transferred.
- Clipboard synchronization can be disabled with the checkbox in the main window.
- UAC prompts, the Windows secure desktop and automatic discovery are not implemented yet.

## Build

Run in Windows PowerShell:

```powershell
.\build.ps1
```

The executable is written to `dist\LanHandoff.exe`. You can launch it directly to preview the interface without installing anything. To also build the signed MSIX installer, first make sure `Microsoft.Windows.SDK.BuildTools` is available in `..\.nuget\packages` (the cache next to the repository). The packaging script uses the `x64` copies of `makeappx.exe` and `signtool.exe` from that package:

```powershell
.\package\build-msix.ps1
```

This produces `LanHandoff.msix`, `LanHandoff.cer`, and `Install-LanHandoff.ps1` in `dist`.

Run the control-channel integration test with:

```powershell
.\dist\LanHandoff.exe --self-test-control-channel
```

The previous `--self-test-dual-channel` argument remains as a compatibility alias and now runs the same control-only test.

## Use on two computers

1. Copy `LanHandoff.msix`, `LanHandoff.cer`, and `Install-LanHandoff.ps1` from `dist` to both PCs.
2. Exit any running LanHandoff instance via the tray menu. In Windows PowerShell opened in that folder, run `.\Install-LanHandoff.ps1`. If prompted, confirm the UAC dialog, verify that the certificate is from your own build, and type `INSTALL` to trust it on this PC. The script does not change Windows sideloading policy.
3. Make sure both Windows network profiles are **Private** and both PCs are connected to the same router. One may use Ethernet and the other Wi-Fi.
4. If Windows Firewall asks, allow the app on Private networks only.
5. On the second PC, select **Второй компьютер**, click **Начать приём**, and note its IPv4 address and six-digit code.
6. On the main PC, select **Основной компьютер**, enter that IPv4 address and code, and choose whether the second PC is to the right, left, above, or below the main PC.
7. Click **Подключить** and move the pointer through the selected edge of the main PC. Move through the opposite edge of the second PC to return.
8. Copy text on either computer and paste it on the other. Clear the shared-clipboard checkbox if copied text must remain local.
9. Close the main window when it is not needed. LanHandoff keeps running in the notification area; double-click its tray icon to reopen it.
10. If anything behaves unexpectedly, press `Ctrl+Alt+F12` on the main PC.

Press `F11` or use the button in the banner to open fullscreen on the current monitor. Press `Esc` or `F11` to return to the previous window size and state.

The second-PC screen shows one preferred physical-LAN IPv4 address and ignores common VPN/virtual adapters. If the connection fails, verify that the two addresses share the same subnet (commonly `192.168.1.x`) and that the router does not enable AP/client isolation for Wi-Fi devices.
