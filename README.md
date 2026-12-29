# Kestrel Slots

An independent, free, MIT-licensed CLI for promoting traffic between two already
running ASP.NET Core instances behind Caddy. Designed for developers who operate
small self-hosted environments without a deployment platform.

**Preview only.** The first release manages proxy cutover, not application
installation or the Windows Service Control Manager. Real Caddy integration
must be tested before production use. No claim of zero downtime is made.

## Requirements
- .NET 10 SDK; Caddy installed and running with its local administration API.
- Two pre-provisioned Kestrel instances on distinct loopback ports, both serving
  a readiness endpoint returning HTTP 200.
- A dedicated Caddyfile importing the managed fragment. Run under an account
  permitted to edit the fragment and reload Caddy. Do not expose the admin API.
- A dedicated, trusted configuration directory; do not edit the fragment or
  Caddyfile concurrently with the CLI.

## Quick start (local test only)

Copy the three files in `examples/` into a private working directory and start
your own test applications on ports 6101 and 6102. From that directory, start
Caddy with `caddy run --config Caddyfile --adapter caddyfile`.

From the repository root:

```sh
dotnet run --project src/KestrelSlots -- status examples/slots.example.json
dotnet run --project src/KestrelSlots -- promote examples/slots.example.json green
dotnet run --project src/KestrelSlots -- promote examples/slots.example.json green --apply
# Explicit reverse promotion
dotnet run --project src/KestrelSlots -- promote examples/slots.example.json blue --apply
```

Without `--apply` promotion is a read-only plan. The CLI checks readiness of both
slots and the proxy before replacing the fragment, validates the complete
Caddyfile, reloads Caddy, then checks the proxy. On failure it attempts to restore
the previous fragment and reload the prior configuration if needed.

Exit codes: 0 success; 1 refused or failed with prior configuration restored;
2 invalid arguments; 3 recovery could not be verified (inspect manually).

Status describes the selected upstream **on disk**, not authoritative live
proxy state. The readiness check tests availability, not application identity
or database compatibility. Keep the old slot running and ensure migrations
are backward-compatible. Sudden process/host termination can interrupt
recovery; operators must retain a backup of the Caddyfile and fragment.
The tool assumes Caddy's default local admin API and a dedicated imported
fragment; it does not detect unrelated reverse-proxy routes.

## Tests

```sh
dotnet build src/KestrelSlots/KestrelSlots.csproj -c Release
dotnet run --project tests/KestrelSlots.Tests/KestrelSlots.Tests.csproj -c Release
```

The test runner is dependency-free and uses simulated runtime responses and
temporary files. It does not start services or connect to a real Caddy
instance. CI targets Windows and Linux. No package has been published.

## Project direction

See [Portuguese documentation](docs/README.pt-BR.md) and
[roadmap](docs/ROADMAP.md). Contributions, reproducible bug reports and
documentation improvements are welcome. Please never submit secrets or
real production configuration.

## Maintainer & community

Created and maintained by **Anderson Martins Boatto**.

- [LinkedIn](https://www.linkedin.com/in/andersonboatto/)
- [Instagram](https://www.instagram.com/andersonboatto/)
- [Boatto Code — Open Source (Discord)](https://discord.gg/AM5tEruF48) for community discussions and collaboration.
- [GitHub issues](https://github.com/AndersonBoatto/kestrel-slots/issues) for reproducible bug reports and feature requests.

Use `kestrel-slots --about` to find the maintainer's links from the CLI.
