# Voltura NetOn

Turn your PC's internet access on or off from the icon next to the clock.

**[Website](https://neton.voltura.se/)** · **[Download for Windows](https://github.com/voltura/voltura-neton/releases/latest)**

[Version 1.0.17](https://github.com/voltura/voltura-neton/releases/tag/v1.0.17) separates current adapter status from saved connections that are no longer present.

[Version 1.0.16](https://github.com/voltura/voltura-neton/releases/tag/v1.0.16) fixes a scrollbar flash when expanding connection details.

[Version 1.0.15](https://github.com/voltura/voltura-neton/releases/tag/v1.0.15) fixes high-DPI clipping, reduces redraws, and adds About NetOn to Settings.

[Version 1.0.14](https://github.com/voltura/voltura-neton/releases/tag/v1.0.14) fixes missing Windows 11 adapters, improves recovery after switching off, and refreshes the main window and settings. See the [fix register](verification/1.0.14-fixes.md) for individual issues and evidence.

## Install

For Windows 10 and 11 (x64). The installer downloads the .NET 10 Desktop Runtime x64 when needed. The portable ZIP requires that runtime to be installed separately. Keep the runtime updated with the latest .NET 10 security patches.

1. Download the Windows installer from the link above.
2. Run Setup and follow the steps. Leave **Start NetOn** checked to open it when Setup finishes.
3. Accept the Windows administrator prompt when NetOn starts.

## Use

- **Left-click the tray icon** to turn internet access on or off.
- **Right-click the icon** to open its menu. Choose **Open NetOn** at the top to see the main window without changing your connection.
- **Green** means network connections are enabled. **Red** means all detected network connections are disabled. **Gray** means the status is unavailable.
- **Open NetOn** shows the main window, with a clickable switch, external IP address, and copy button.
- **Refresh status** in the tray menu checks adapter status and refreshes the external IP while the main window stays hidden.
- **Show connection details** expands the adapter dropdown and status information. The window opens with these details hidden.

OFF disables the PC's network connections, including Ethernet and Wi-Fi. ON restores the connections that were enabled before OFF. An enabled connection still needs an available network and internet service.

## If your adapter is missing

1. Right-click the NetOn icon next to the clock and choose **Open NetOn**.
2. Select **Show connection details**, reconnect any USB adapter or dock, then select **Refresh**.
3. If you switched off earlier, choose **Turn on** to restore your saved connections. If a previously connected adapter is missing, reconnect it and try again.
4. On Windows 11, open **Settings → Network & internet → Advanced network settings** to enable the adapter directly. If it is also missing there, check **Device Manager → Network adapters**.

The adapter list lets you inspect individual connections. The switch applies to all detected connections. NetOn keeps a missing device's saved identity for a later retry. A replacement device with the same name can have a different identity.

## Schedule

Choose **Schedule** from the tray menu to turn internet on or off after **10 minutes, 30 minutes, 1 hour, 2 hours, 4 hours, 8 hours, or 24 hours**.

The schedule shows a countdown and can be canceled or replaced. Keep NetOn running in the tray until the scheduled time. Choosing **Exit NetOn** cancels the schedule. If the PC sleeps past that time, the change runs when NetOn resumes. Manual switches leave the schedule in place.

## Settings

Open **Settings** from the main window or tray menu to choose:

- Light, Dark, or Follow Windows appearance.
- Recorded voice - English, or an installed Windows voice.
- Mute all sounds.
- Start with Windows.
- Colors for the on and off icons.

Changes are saved automatically.

## Close NetOn

Closing the main window hides it to the tray. Choose **Exit NetOn** from the tray menu or main window to close the app.

Exiting leaves network connections in their current state. If they are off, open NetOn and turn them on to restore them.

## Building a release

Run `pwsh -File scripts/build-release.ps1` on Windows with .NET 10, NSIS, Windows SDK SignTool, and the Voltura AB code-signing certificate and private key in the current user's certificate store. The build signs and timestamps the setup executable and fails if verification fails. The certificate is self-signed, so Windows may still show an unknown publisher on computers that do not trust it. The private key is not stored in this repository.
