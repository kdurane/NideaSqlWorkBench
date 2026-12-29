# Server checks

End-to-end checks of everything that can damage data: the real table editor, SQL editor, results grid, dump / restore and
import code, run without a screen against real MariaDB servers. Not part of `dotnet test` (they need a server).

```
dotnet run --project tests/NideaSqlWorkbench.ServerChecks -- 3307 3308      # every part, on each of these ports
dotnet run --project tests/NideaSqlWorkbench.ServerChecks -- 3308 dump -v   # one part, listing what passed too
```

Parts: `tables`, `editor`, `grid`, `objects`, `dump`, `import`. They run at the same time, each in its own process, and
the exit code is the number of parts that failed.

Use throwaway servers, for example:

```
podman run -d --name mdbwb-1011 -p 127.0.0.1:3308:3306 -e MARIADB_ROOT_PASSWORD=wbtest mariadb:10.11
```

It connects as root to 127.0.0.1 (password `wbtest`, or `NSW_CHECK_PASSWORD`), and only creates and drops schemas and accounts
whose names start with `nsw_check_`. It doesn't touch the app's own settings, history or saved passwords. **Never point it
at a real server**, including through an SSH tunnel on a local port.
