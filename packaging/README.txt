WEN Audio Bus 4.0.0 - quick start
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

New in 2.0: the plugin rack
---------------------------
  In the full mixer, the "插件链" button opens the plugin rack. It
  lists one chain per track plus the master chain. On the selected
  chain you can

      add a VST3 plugin      -> scan, pick, add
      reorder                -> the up and down arrows
      bypass                 -> the bypass button (the plugin keeps its
                                state and its place, it is not removed)
      open its own window    -> the "界面" button
      edit its parameters    -> the "参数" button
      correct its delay      -> type milliseconds; empty means "no
                                correction, use what the plugin reports"
      remove it              -> the "移除" button

  Everything you build is remembered. Each plugin runs in its own
  helper process, so a plugin that crashes takes only its own process
  down: the audio keeps running, the chain carries on without it, and
  the rack says so.

  Reading plugins from disk happens only when you press "扫描"; WEN
  never scans the machine behind your back.

  * What the rack does NOT do yet: without a virtual audio device
  installed, WEN cannot take another application's sound away from the
  default output, so the plugins process the mix but you do not hear
  the result on that application. See the device guide below.

Optional: the virtual audio device
----------------------------------
  To hear processed audio you need a second, silent output that WEN
  can send an application to. That requires a virtual audio device,
  which is a driver and therefore a separate, explicit decision:

      see  V2-虚拟音频设备接入指引.md

  WEN never installs a driver, never asks for elevation and never
  changes your default playback device. If your machine already has an
  unused, silent playback endpoint, WEN can use it as it is.

Where your settings live
------------------------
      E:\WEN Audio Bus Data

  Setup and removal never touch that folder. Your volume and mute
  values per application, and the plugin chains you built, survive an
  uninstall, so installing WEN again finds them exactly as you left
  them.

Upgrade
-------
  Run the newer Install.cmd over the installed copy. Settings,
  snapshots, application records and plugin chains are kept.

  Upgrading from 1.0.0, 2.0.0 or 3.x needs nothing special: the folder, the
  registry entry and the shortcut names are the same, so 4.0.0 replaces
  the program files and keeps every setting.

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

Verifying what you downloaded
-----------------------------
  SHA256SUMS.txt next to the zip covers the zip and every file in the
  package folder. The copy inside the folder covers that folder only,
  so an unpacked package can be checked in place:

        Get-FileHash .\Payload\WENAudioBus.exe -Algorithm SHA256

  BUILD-INFO.txt records the version, the git commit the package was
  built from, the file count and the executable's own hash.

  This version is NOT code signed. Windows SmartScreen may therefore
  say "unknown publisher". That is stated here rather than hidden, and
  nothing in this package tries to get around it.

Files in this package
---------------------
  Install.cmd / Install.ps1        per-user installer
  Uninstall.cmd / Uninstall.ps1    per-user uninstaller
  Payload\                         the program itself
  BUILD-INFO.txt                   version, commit and hashes
  SHA256SUMS.txt                   checksums of this folder
  *.md                             release notes, user guide,
                                   known limits, device guide

See V2-用户使用说明.md for the full guide (Chinese).
