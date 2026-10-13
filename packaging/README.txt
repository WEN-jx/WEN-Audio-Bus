WEN Audio Bus 1.0.0 - quick start
================================================================

Install
-------
  Double-click  Install.cmd

  * No administrator rights are needed.
  * It installs for the current user only, into
        %LOCALAPPDATA%\WEN Audio Bus
  * Nothing is written to Program Files or to HKLM.
  * No driver and no Windows service is installed.

  You can also run it from a command prompt:

        powershell -NoProfile -ExecutionPolicy Bypass -File Install.ps1
        powershell -NoProfile -ExecutionPolicy Bypass -File Install.ps1 -Launch

First start
-----------
  Double-click "WEN Audio Bus" on the desktop, or start it from the
  Start Menu. Setup creates both shortcuts; they point at the same
  program and carry no launch arguments.

  WEN opens no window: it waits quietly in the notification area
  (the tray, next to the clock).

Use
---
  * Click the tray icon          -> the compact panel opens
  * Move an application slider   -> that application's volume
  * Click its speaker button     -> that application's mute
  * The top strip                -> the default output device and
                                    the system master volume
  * "Full Mixer" button          -> every application WEN knows about
  * Click anywhere else          -> the panel hides again

  Closing a window only hides it. WEN keeps running until you choose
  Exit from the tray menu.

Where your settings live
------------------------
      E:\WEN Audio Bus Data

  Setup and removal never touch that folder. Your volume and mute
  values per application survive an uninstall, so installing WEN
  again finds them exactly as you left them.

Upgrade
-------
  Run the newer Install.cmd over the installed copy. Settings,
  snapshots and application records are kept.

Remove
------
  Double-click  Uninstall.cmd
  or use Windows Settings > Apps > Installed apps > WEN Audio Bus.

  Removal deletes the program folder, the desktop shortcut, the
  Start Menu shortcut and the registry entry. It does NOT delete your
  personal data. A shortcut on the desktop that WEN did not create is
  left alone.

  If Windows is holding a shortcut open, the installer and the
  uninstaller print a warning and carry on - everything else is still
  installed or removed. You can delete the shortcut by hand later, or
  simply restart Explorer.

Files in this package
---------------------
  Install.cmd / Install.ps1        per-user installer
  Uninstall.cmd / Uninstall.ps1    per-user uninstaller
  Payload\                         the program itself
  BUILD-INFO.txt                   version, commit and hashes
  *.md                             release notes, user guide,
                                   known limits and the V2 list

See V1-用户使用说明.md for the full guide (Chinese).
