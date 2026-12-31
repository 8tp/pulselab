# Security

## Report a vulnerability

Please report it in private: [open a private report](https://github.com/8tp/pulselab/security/advisories/new) (Security tab,
"Report a vulnerability"). Do not open a public issue.

Tell us the version or commit, what an attacker needs and what they gain, and the steps to repeat it. Leave out serial
numbers and traces of your own. You will get an answer as soon as someone has read it. This is a spare-time project, so please
allow some time for a fix before you publish details.

Only the newest release and `main` get fixes.

## What PulseLab touches

| | |
|---|---|
| **Rights** | The app runs as the current user. Only the USB activity recording, the driver measurement and changes to devices ask for administrator rights, each for one task. For that the app starts itself again, so whoever can change the PulseLab folder can change what gets these rights. If other people use your PC, put PulseLab in a folder that only administrators can write to. That does not stop a program that already runs as you: Windows hands your environment variables to administrator tasks too, and does not treat its prompt as a barrier between programs of one user. |
| **Network** | None. There is no telemetry. The update check has no address and no key, so it is off. **Read Bridge status** asks a program on your own PC (127.0.0.1). |
| **System settings** | Power plans, device power saving and USB interrupt assignment change only after you press a button. The old values are saved first. [How to restore them](docs/diagnostics.md#recovery). Removing PulseLab does not restore them. |
| **Files** | Runs and reports are in `Documents\PulseLab`. Settings, logs and old power values are in `%LocalAppData%\PulseLab`. What an administrator task saves is in `C:\ProgramData\PulseLab`, where only administrators can write. |

## Before you share a file

- **A trace (`.plab`)** contains movement, button presses with their times, the name of the mouse, a code that links traces of
  the same mouse, and the names of the busiest programs. **Export → Anonymous trace** removes names, the code and the programs,
  and shifts all times. Movement and clicks remain.
- **Details** and `pulselab devices --details` show serial numbers and device paths. So does `verify-affinity`.
- **Interrupt reports** contain memory addresses of drivers. **Logs** contain paths.

## Downloads

The files are not signed yet. GitHub builds each release from the source of its tag and records that. With the
[GitHub command line](https://cli.github.com/) you can check that a file is the one GitHub built:

```sh
gh attestation verify Unsigned-PulseLab-v0.0.1-Setup-x64.exe --repo 8tp/pulselab
```

`SHA256SUMS.txt` shows only that a download is complete. You can also [build from source](docs/building.md).
