# Security

## Reporting a problem

Please don't open a public issue for a security problem. Use **Report a vulnerability** on the repository's Security tab
on GitHub, which only the maintainers can see. Say which version, what happens, and how to make it happen; leave out real
host names, passwords and data.

Only the latest release gets fixes.

## What the app does with your secrets

- **Passwords** (database, SSH, key passphrases) are kept only in the system's keyring: libsecret on Linux, Keychain on
  macOS, Credential Manager on Windows. Without one they are asked for each time. They're never in the connection files.
- **The data folder** (`~/.config/NideaSqlWorkbench` on Linux) has connections without passwords, settings, open tabs and
  the SQL history. It's readable only by your account. The history has the statements you ran, with the values in them;
  passwords in statements like `CREATE USER` are masked.
- **Encryption**: "Preferred" uses TLS if the server has it, and the app says so when a connection to another computer
  isn't encrypted. Choose "Required" (or "VerifyCA" / "VerifyFull") to refuse anything else, or use an SSH tunnel.
- **SSH host keys** are shown the first time and checked from then on.
- **sudo** (server logs, options file, start and stop) is used only where the login isn't allowed to do something itself.
  Its password is asked for, kept in memory while the page is open, and never put on a command line.
- The app sends nothing anywhere but to the servers you connect to. There's no telemetry and no update check.
