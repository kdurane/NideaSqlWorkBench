# Nidea SQL Workbench

An SQL editor and server administration tool for MariaDB (MySQL mostly works too), in the spirit of MySQL Workbench's
simple, well laid out UI — rebuilt from scratch in C# with [Avalonia](https://avaloniaui.net/) and
[Dock](https://github.com/wieslawsoltes/Dock), so every tab can be dragged anywhere or torn off into its own window.
No modelling: just the parts used day to day.

## Features

- **Tabs come back**: each connection's open query tabs (text, file, schema, caret) are saved every few seconds and
  reopened on the next connect.
- **Connections**: a start window with connection tiles and groups (also reachable from the main window to open
  another server); passwords in the system keyring (libsecret, Keychain,
  Credential Manager); one-click import of MySQL Workbench's connections (and the passwords it saved).
- **Ways to connect**: TCP/IP with TLS, a local socket, or an SSH tunnel (key or password, host keys checked). A connection
  can be marked as a **production server**: it's shown in red, and statements that can't be undone are asked about.
- **SQL editor**: syntax colouring, schema-aware completion (tables, aliases, columns, functions, keywords…), errors
  underlined as you type, the selected word highlighted elsewhere, functions explained and table and column details on hover, folding, run all / current statement / selection, stop, row limit, auto-commit / commit /
  rollback, beautify, find/replace, history, snippets, and the server's own SQL help on F1.
- **Results**: a fast custom grid (only visible cells are drawn), sort (Shift+click for more columns), filter, in-place editing of single-table results
  with a primary key (reviewed UPDATE/INSERT/DELETE applied in one transaction). Also as a form, text, vertical text,
  field types, query statistics or a drawing of spatial values. Pin results; paste rows in; copy as CSV, JSON, Markdown,
  INSERT, UPDATE or IN (…); export to CSV, TSV, JSON, SQL, Excel, HTML, XML, Markdown; view and load BLOBs.
- **Navigator**: schemas, tables, views, routines, triggers, events, columns, indexes, foreign keys; filter; system
  schemas hidden by default; buttons on the row under the pointer (info, edit, select rows, run) and right-click
  actions (send SELECT/INSERT/UPDATE/CREATE to the editor, alter, inspect, truncate, drop…). Editing a view, routine,
  trigger or event opens its CREATE OR REPLACE script in an SQL tab with an Apply button, laid out readably (views are
  stored as one line by the server; one-line routine bodies get their blocks indented).
- **Table editor** (create / alter: columns, indexes, foreign keys, triggers, partitions, options) and **Table inspector**.
- **Schema tools**: compare two schemas (also on two servers) and get the script that makes one like the other, copy a
  schema, search the data of many tables, create and alter schemas.
- **Visual Explain** from `EXPLAIN FORMAT=JSON`.
- **Administration**: server status with live charts, client connections (kill, locks and who waits for whom), users,
  roles and privileges, status and system variables, performance reports (`sys` schema) and performance_schema setup,
  data export (mysqldump-compatible SQL, one file or a file per table, optional gzip) and data import/restore, table
  data import from CSV, JSON and Excel. All in C#: no client programs needed.
- **The server's computer** (this one, or over SSH): error, slow query and general logs, the options file, and starting
  and stopping the server.

- **Settings**: theme (dark or light), a text size per area (interface, SQL editor, result grids, navigator,
  output), editor and navigator options.
- Its own window title bar and buttons on every platform (on Linux the system keeps only the border).

Not in it, on purpose: modelling (EER diagrams), Python scripting, the migration wizard, and MySQL Enterprise features.

## Download

Releases have a build for Windows, Linux and macOS with everything it needs. Unpack it and run `NideaSqlWorkbench`. The
builds aren't signed: Windows SmartScreen and macOS Gatekeeper warn about that the first time (on macOS:
`xattr -dr com.apple.quarantine <folder>`).

It's developed and tested on Linux, against MariaDB 10.11 to 13.0. The Windows and macOS builds are far less tested.

Before using it on a server that matters, have a backup: this is a tool that changes data, and comes with no warranty.

## Building

Requires the .NET 11 SDK.

```
dotnet build NideaSqlWorkbench.slnx
dotnet run --project src/NideaSqlWorkbench
dotnet test tests/NideaSqlWorkbench.Tests
```

After changing anything that writes SQL or data, also run the [server checks](tests/NideaSqlWorkbench.ServerChecks/README.md)
against throwaway MariaDB servers in containers.

## Layout

- `src/NideaSqlWorkbench` — the Avalonia app (Views, ViewModels, Services, Controls, Editor, Styles)
- `src/NideaSqlWorkbench.Core` — no UI: SQL lexer/splitter/formatter, completion, connections, schema reading, DDL
  generation, dump/restore
- `src/AvaloniaEdit` — our copy of AvaloniaEdit (MIT, see its LICENSE and UPSTREAM.md)
- `tests/NideaSqlWorkbench.Tests` — unit tests, no server needed
- `tests/NideaSqlWorkbench.ServerChecks` — end-to-end checks against real servers in containers

The UI follows MySQL Workbench's ideas and layout, but contains none of its code or artwork.

## Licence

MIT — see [LICENSE](LICENSE). What it's built with is listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
Security problems: see [SECURITY.md](SECURITY.md).

MariaDB is a trademark of MariaDB plc; MySQL is a trademark of Oracle. This project isn't affiliated with or endorsed
by either.
