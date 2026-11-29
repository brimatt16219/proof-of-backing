# 0016. Command line details

- Status: accepted
- Date: 2026-11-28

## Context

Section 10 asks for a commented `program.json` template, but section 4 allows no comments in JSON. It names `--json`, `--quiet` and `--no-color` without defining them. It does not say how an escrow key is created.

## Decision

- `pob program init` writes a configuration that parses as it is, and explains each field in a notes file next to it (`program.notes.md`). A JSON file with comments could not be used.
- `pob keys generate` has `--use signing` (the default) and `--use escrow`. An escrow key is a JWK without `alg` and `use`, so it cannot be used to sign by mistake. Existing files are never overwritten. Names are letters, digits, hyphens and underscores, so they cannot leave the folder.
- `--json` prints one canonical JSON object on one line at the end. It always has `exit_code`. Verify commands and audits add `report`, which is exactly the verification report of section 4. Failures add `error` with `code` and `message`. Remarks are in `notes`. Amounts are strings. `pob bank-sim serve` prints its address as a JSON line when it starts, and the final object when it stops.
- `--quiet` prints only errors. The exit code tells the result. With `--json` the object is still printed.
- Errors always go to the error stream as text, also with `--json`.
- Colors mark status words only. They are used on a terminal, and not with `--no-color`, with `NO_COLOR` set, or when the output is redirected. The text is the same with and without colors.
- Exit code 64 is for a bad command line and for an input file that does not exist. 3 is for input that is read and rejected, for failed integrity checks and for refused actions. 70 is for other failures, and for a canceled command. A command group without a command is 64.
- `pob bank-sim serve` hosts the simulator in the same process, on the loopback address only. The tool therefore needs the ASP.NET Core runtime.
- A web request that times out is reported like an unreachable host.
- `pob demo run` and `pob vectors` follow with the scenarios and vectors. A test compares the command tree with a list, so no command can be added without a test of its help and its missing options.

## Consequences

- Scripts can use `--json` for every command and compare reports byte for byte.
