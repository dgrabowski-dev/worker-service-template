# Changelog

## [Unreleased]

## [1.1.2] - 2026-12-25
.1.1 was tagged but never published: its release run failed before pushing to NuGet (the generated-project test ran from outside the project, so the new test platform was not switched on). 1.1.2 fixes the release workflow and contains the same template.

### Changed

- Generated projects test with xUnit 4 (xunit.v3 4.0.4, xunit.runner.visualstudio 4.0.2, Microsoft.NET.Test.Sdk 18.13.0) on Microsoft.Testing.Platform, switched on in the generated `global.json`. `dotnet test` works as before; to name a project, use `dotnet test --project <path>`.

## [1.1.0] - 2026-12-25

### Added

- `Worker:AttemptTimeout`, optional: an attempt that runs longer has its token cancelled and counts as a failed attempt (retried, then dead-lettered with the timeout as the reason). Shutdown still hands the item back. Checked at startup to be shorter than `StuckAfter`. Three tests, and a validation case.
- README: wiring a real broker, with an SQS `IWorkSource` (compiled against AWSSDK.SQS 4) and how to set the visibility timeout from the worker's settings; the same operations for Service Bus and RabbitMQ.
- README: the package is `netstandard2.0` only as a template package; generated projects target .NET 10.
- The work-item flow diagram is an image, so it shows on nuget.org as well as GitHub.
- Repository and release notes links in the package metadata.

## [1.0.1] - 2026-12-25

### Added

- A package icon, shown on nuget.org and in the README.

## [1.0.0] - 2026-12-25

First release.

### Added

- `worker-pro` template: processing loops with retries and dead-lettering, two-token graceful shutdown, heartbeat liveness, lifetime-aware readiness, validated settings, Serilog, OpenTelemetry, chiseled Docker image, Aspire dashboard compose file.
- Options `--docker` and `--concurrency`.
