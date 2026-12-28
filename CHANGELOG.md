# Changelog

All notable changes to **Tamp.Sccache** are recorded here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [SemVer](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.3.0] - 2026-12-28 - Redis with a password, and S3 endpoints over the protocol you wrote

### Fixed

- **`SetRedis` with a password or a non-zero `db` stopped the sccache server from starting** (#21). The URL went into
  `SCCACHE_REDIS`, sccache's deprecated full-URL variable, which refuses to be combined with a separate user name,
  password or database: `sccache --start-server` exited 2 with *"`username`, `password` and `db` has no effect when
  `url` is set"*. The URL now goes into `SCCACHE_REDIS_ENDPOINT`. Everyone who passed `password` or `db` was affected,
  in every earlier version of this package.

  A user name, password or `?db=` inside the URL keeps working. sccache ignores all three inside
  `SCCACHE_REDIS_ENDPOINT`, so they are taken out of the URL and passed in their own variables, the password as a
  `Secret`. sccache no longer writes that password to its log.

- **`SetS3Endpoint` used its `usePathStyle` flag to choose the protocol** (#22). It was written out as
  `SCCACHE_S3_USE_SSL`, which overrides the endpoint's scheme. With the default, `http://minio:9000` was contacted over
  HTTPS and the server did not start; with `usePathStyle: false`, an `https://` endpoint was contacted over plain HTTP.
  The endpoint's scheme now decides, and `usePathStyle: false` asks for virtual-host addressing through
  `SCCACHE_S3_ENABLE_VIRTUAL_HOST_STYLE` (sccache 0.11.0 or newer; older versions ignore it and use path style).

### Added

- `SetRedisUsername(name)` / `RedisUsername`, for a Redis with ACL users (`SCCACHE_REDIS_USERNAME`) (#21).
- `SetS3UseSsl(bool)` / `S3UseSsl`, to override the endpoint's scheme on purpose (#22).

### After upgrading

- **If you pass `usePathStyle: false` only to reach an `http://` server, remove it.** It now does what its name says,
  and the bucket is looked up as `bucket.host`.
- **If you pass `usePathStyle: false` with an `https://` endpoint**, the connection is now encrypted; until now it was
  not.
- An endpoint without a scheme keeps the protocol it had: HTTPS by default, HTTP with `usePathStyle: false`. Write the
  scheme to be explicit.
- A password inside a Redis URL is now percent-decoded, as in any URL. If yours contains a literal `%` followed by two
  hexadecimal digits, write the `%` as `%25`, or better, pass the password as the `Secret` argument.
- A value given both in the Redis URL and as a separate setting throws `InvalidOperationException`.
- If `SCCACHE_REDIS` is set in the environment the build runs in, unset it: sccache accepts only one of the two
  variables.
- If your own code reads `SCCACHE_REDIS` from the plan's environment, read `SCCACHE_REDIS_ENDPOINT` instead.

## [0.2.0] - 2026-11-20 - .NET 11 in, .NET 8 and .NET 9 out

### Changed

- **Multi-targets `net10.0;net11.0`** instead of `net8.0;net9.0;net10.0` ([ADR 0015](https://github.com/tamp-build/tamp/blob/main/docs/adr/0015-target-framework-strategy.md)). .NET 11 shipped 2026-11-10 and .NET 8 and .NET 9 reached end of support the same day; the rule is to add a TFM the day a release ships and drop one the day Microsoft ends its support. `global.json` pins SDK 11.0.100.

  **If you target `net8.0` or `net9.0`, stay on the previous version** — this one carries no assets your project can resolve.

- **`Tamp.*` pinned to 1.21.0**, which carries a SARIF fix worth knowing about if this project's output is read as evidence: before 1.21.0, a SARIF result whose scanner omitted `level` was read as `none` — the least severe value — instead of the declared `warning`, on every runtime before net11 ([tamp#166](https://github.com/tamp-build/tamp/issues/166)).

- **Publishing moved to nuget.org trusted publishing (OIDC).** The `tamp_nuget_api_key` org secret expired 2026-11-01 along with every other pre-2026-08-17 nuget.org key. The publish job now mints a short-lived key from its own OIDC token, so there is no long-lived credential to rotate or leak.

## [0.1.1] — 2026-09-27

### Added

- Package now ships XML documentation files (`.xml`) alongside the assembly, so consumers get IntelliSense and API docs. (Mirrors [tamp-build/tamp#3](https://github.com/tamp-build/tamp/pull/50).)


## [0.1.0] - 2026-05-13

### Added

- Initial release. Wraps [mozilla/sccache](https://github.com/mozilla/sccache) —
  the shared compilation cache that drops in transparently via
  `RUSTC_WRAPPER`. Filed under TAM-193. Addresses DasBook wishlist #3 for the
  Rust-compile-output side (the dep-restore and Vite-build-output sides stay
  with `actions/cache` + `Tamp.Turbo.V2` respectively).

#### Daemon lifecycle verbs

- **`Sccache.Start(...)`** — `sccache --start-server`. Backend storage knobs +
  log level + server port + idle timeout.
- **`Sccache.Stop(...)`** — `sccache --stop-server`.
- **`Sccache.Stats(...)`** — `sccache --show-stats` (default) or
  `--show-adv-stats` (`.SetAdvanced()`). `SetJson()` for machine-readable
  output.
- **`Sccache.ZeroStats(...)`** — `sccache --zero-stats`. Useful at build start
  so end-of-build stats reflect only this run.
- **`Sccache.Version(...)`** — diagnostic.
- **`Sccache.Raw(...)`** — escape hatch (covers `sccache <compiler> <args>`
  direct-wrapper invocations).

#### Storage backends (mutually exclusive)

Backend configuration flows through env vars (sccache's actual API surface for
backend selection is environmental, not CLI flags). Mutual exclusion is
validated at `ToCommandPlan(...)` time — `InvalidOperationException` with a
message naming the exclusion.

- **Local disk** — `SetLocal(dir, cacheSize?)` →
  `SCCACHE_DIR`, `SCCACHE_CACHE_SIZE`.
- **Amazon S3** (and S3-compatible like MinIO / R2) —
  `SetS3(bucket, region, keyPrefix?)` + optional `SetS3Endpoint(...)`,
  `SetS3NoCredentials(...)`.
- **Azure Blob** — `SetAzureBlob(container, Secret connectionString, keyPrefix?)`.
  Connection string is `Secret`-typed and masked in CommandPlan trace.
- **Google Cloud Storage** —
  `SetGcs(bucket, keyPath?, rwMode?, keyPrefix?)`.
- **Redis** — `SetRedis(url, Secret? password, db?, ttlSeconds?)`.
  Password is `Secret`-typed.
- **Memcached** — `SetMemcached(endpoint, ttlSeconds?)`.
- **GitHub Actions cache** — `SetGitHubActionsCache(version?)` —
  uses the GHA cache as the storage backend with no separate infra.

#### Helper

- **`Sccache.RustcWrapperEnv(sccacheExecutable?)`** — returns the canonical
  env-var dict `{ "RUSTC_WRAPPER": "sccache" }` to merge into any `Tamp.Cargo`
  settings. The one-liner that turns "sccache is installed" into "sccache is
  actually wired into your build".

### Requires

- **Tamp.Core ≥ 1.6.0.** Tamp.Core 1.6.0 (TAM-196) made `Secret.Reveal()` public
  and shipped the TAMP004 analyzer that flags non-approved Reveal sites. Older
  Tamp.Core versions used per-satellite `InternalsVisibleTo` entries; this
  satellite shipped under the new regime — no IVT entry required, just the
  canonical `*Settings` class shape that the TAMP004 analyzer recognizes as
  approved.

### Validation

- Multiple-backend configurations rejected with a message naming the constraint.
- `IdleTimeoutSeconds >= 0` validated.

### Tests

- 26 unit tests covering positive paths plus negative cases (mutual exclusion,
  range validation, Secret flow-through to `CommandPlan.Secrets`).

### Notes

- Fifth non-.NET-ish satellite, following Cargo → Tauri.V2 → Msix →
  MicrosoftStoreCli. First infrastructure-tier satellite (not a "do a verb"
  wrapper — more a "configure a daemon" wrapper). Pattern still mirrors the
  others: settings classes, fluent setters, facade, `Raw` escape hatch,
  multi-target net8/9/10.

- This satellite covers the Rust-compile side of DasBook wishlist #3.
  Other parts of that wishlist line (dep-restore, Vite build output) stay at
  the CI YAML layer (`actions/cache`) or with `Tamp.Turbo.V2` respectively —
  Tamp.Sccache doesn't try to be a build-system replacement, just a
  drop-in compile cache for the slowest part of a Rust CI run.
