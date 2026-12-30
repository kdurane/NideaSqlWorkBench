# Server checks

End-to-end checks of everything that can damage data: the real table editor, SQL editor, results grid, dump / restore and
import code, run without a screen against real MariaDB servers. Not part of `dotnet test` (they need a server).

```
dotnet run --project tests/NideaSqlWorkbench.ServerChecks -- 3307 3308      # every part, on each of these ports
dotnet run --project tests/NideaSqlWorkbench.ServerChecks -- 3308 dump -v   # one part, listing what passed too
```

| Part | What it checks |
|---|---|
| `tables`, `objects` | the table and object editors' SQL, and what's left when part of it fails |
| `editor`, `grid`, `import` | scripts, transactions, dropped connections, grid edits, table data import |
| `dump`, `bytes` | dump and restore; `bytes` every kind of value and encoding |
| `safety`, `users` | questions before what can't be undone, file handling, accounts and roles |
| `tools`, `pages` | compare, copy, search, partitions, logs, locks, performance: first the core code, then the pages |
| `ui-…` | the real app, with nothing shown: every page in both themes, no broken bindings; close and restart |
| `ssh` | the server's computer over SSH. Only when named: it stops the server and changes its options (below) |

They run at the same time, each in its own process, and
the exit code is the number of parts that failed.

Use throwaway servers, for example:

```
podman run -d --name mdbwb-1011 -p 127.0.0.1:3308:3306 -e MARIADB_ROOT_PASSWORD=wbtest mariadb:10.11
```

It connects as root to 127.0.0.1 (password `wbtest`, or `NSW_CHECK_PASSWORD`), and only creates and drops schemas and accounts
whose names start with `nsw_check_`. It doesn't touch the app's own settings, history or saved passwords. **Never point it
at a real server**, including through an SSH tunnel on a local port.

More, with environment variables:

- `NSW_CHECK_CONTAINER_3308=mdbwb-1011`: `bytes` also restores dumps made by `mariadb-dump` in that podman container.
- `NSW_CHECK_SHOTS=folder`: the `ui-…` parts save a picture of each page there.
- `NSW_CHECK_SSH=2299:admin:password`: SSH port, user and password for `ssh`. It needs a container with systemd, sshd, sudo
  and MariaDB, whose root account has the check password from any host. Set `HOME` to an empty folder, or your own
  SSH keys are tried first:

```
FROM ubuntu:24.04
RUN apt-get update && apt-get install -y systemd systemd-sysv dbus openssh-server sudo mariadb-server \
 && useradd -m -s /bin/bash admin && echo 'admin:password' | chpasswd && usermod -aG sudo admin \
 && sed -i 's/^bind-address.*/bind-address = 0.0.0.0/' /etc/mysql/mariadb.conf.d/50-server.cnf
CMD ["/sbin/init"]
```
