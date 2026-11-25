# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).

## [1.0.0] - Unreleased

### Added

- `PushimoClient.SendAsync` for `POST /v1/push` with every supported field: `Source`, `Title`, `Message`, `Priority`, `Url`, `ImageUrl`, `Metadata`, `DedupeKey`, `Devices`.
- `GetAccountAsync` (`GET /v1/account`) and `GetUsageAsync` (`GET /v1/usage`).
- Typed exceptions deriving from `PushimoException`.
- Automatic retries for network errors, timeouts, 409, 429 and 5xx, with one `Idempotency-Key` per send. `CancellationToken` on every call.
- Targets .NET Standard 2.0 and .NET 8. Requires Pushimo API 0.10.0 or later (contract v1.9).
