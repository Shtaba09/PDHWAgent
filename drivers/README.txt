PAWNIO 2.2.0 — DRIVER PACKAGE
Original user-provided PawnIO_setup.exe, preserved byte-for-byte.
SHA256: 1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032
The installer advertises redistribution unmodified.
Official installer: https://github.com/namazso/PawnIO.Setup/releases
Driver source and copyright notice: https://github.com/namazso/PawnIO
Driver GPL-2.0-or-later, with the upstream interface exception; see upstream README and COPYING.txt.

extracted-x64 contains the original INF/SYS/CAT from CAB folder 9 in this installer.
The SYS describes itself as PawnIO Official Build, version 2.2.0, machine x64.
Extracted for inspection/reference only; agent uses the full original installer to create the Root\PawnIO device, stage driver and register installation correctly.
No modifications to installer, INF, SYS or CAT; their signatures were not cryptographically verified in the Linux build environment.

At first launch, absent PawnIO: Yes/No offer before opening the hardware reader.
Yes runs drivers\PawnIO_setup.exe -install with elevated rights and visible UI.
No is remembered in ProgramData\HardwareAgent\pawnio-prompt-v1.txt.
Failed/cancelled installation does not mark the prompt complete; retry next launch.
Existing installations skip the prompt. No automatic updates or uninstalls.
Manual retry: agent button «Драйвер датчиків». Restart agent after manual install.
Exit code 3010 requests Windows restart; agent does not reboot Windows itself.
Never uses -unrestricted, -silent or Windows security modifications.
Windows 10 RS5 (17763) or later required by bundled driver. Windows 11 supported.