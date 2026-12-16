# ADR-274: Daedalus.Web's AOT exception and where ZeroAlloc.Scheduling and Resilience fit

## Status

accepted (2026-12-15)

## Context

Product-line ADR-222 asks applications to ship as Native AOT and libraries to set `IsAotCompatible`, or a product ADR to say why not. Product-line ADR-220 makes ZeroAlloc libraries the default and asks for a recorded reason when one fits and is not used. A conformance check on 2026-12-13 found three gaps ([#474](https://github.com/MarcelRoozekrans/Daedalus.NET/issues/474), [#476](https://github.com/MarcelRoozekrans/Daedalus.NET/issues/476)):

* `Daedalus.Web` does not publish as Native AOT, and no ADR says so. `src/Daedalus.Web/Daedalus.Web.csproj` sets `PublishAot`, `PublishTrimmed` and `EnableTrimAnalyzer` to false, and `eng/aot/baseline.json` holds 196 trim warnings for Web. Api, Cli, Migrations and Sandbox already publish native with a baseline of 0 (Daedalus ADR-045, phase 3.6).
* No library sets `IsAotCompatible`. Commit 062e361c has since marked every project as not packable, so the product-line check no longer counts them, but the native apps still link Domain, Application, Infrastructure, Agents and ServiceDefaults.
* Recurring runs use Cronos where product-line's [docs/zeroalloc.md](https://github.com/MarcelRoozekrans/product-line/blob/main/docs/zeroalloc.md) points to ZeroAlloc.Scheduling, and the GitHub clients and the Web API client use `AddStandardResilienceHandler` from Microsoft.Extensions.Http.Resilience where it points to ZeroAlloc.Resilience. No reason was recorded for either.

A build of the five libraries with `IsAotCompatible` on 2026-12-15, on net10.0 and net11.0, gave no trim or AOT warnings.

## Decision

* `Daedalus.Web` is an exception to ADR-222's Native AOT rule. It is a Blazor WebAssembly client: it runs on the .NET WebAssembly runtime in the browser, and `PublishAot` does not apply to that runtime. Its AOT target is WebAssembly AOT, `RunAOTCompilation=true`, which is phase 3.7 of milestone 3.
* Until phase 3.7, Web publishes without trimming, and CI counts its trim warnings from a `RunAOTCompilation` publish against `eng/aot/baseline.json` in both directions (`eng/aot/count-warnings.sh --check`). The count may only fall. [#410](https://github.com/MarcelRoozekrans/Daedalus.NET/issues/410) turns the trim analyzer on in Web's own build; the other projects it lists already have it on.
* Domain, Application, Infrastructure, Agents and ServiceDefaults set `IsAotCompatible`, so the trim and AOT analyzers check them in every build with warnings as errors. They stay not packable. A project that ships on NuGet later needs a `Daedalus.NET.*` package id and package validation as well (product-line ADR-013, ADR-252).
* Recurring runs stay on Cronos and a `BackgroundService` sweeper, as an exception to ADR-220. ZeroAlloc.Scheduling takes a cron expression from `[Job(Cron = ...)]` at compile time. Daedalus stores a cron string per schedule entity at run time, parses it in `ScheduleReconciler` and `ScheduledRunStore`, and treats `ScheduledRuns.NextRunAt` as the source of truth with an idempotent sweep, so a durable job store adds nothing (ROADMAP, correction of 2026-09-21).
* Resilience moves to ZeroAlloc.Resilience. The owner brought the Resilience half of phase 3.8 forward on 2026-12-15. ZeroAlloc.Resilience has no `HttpClient` handler, so its policies go on interfaces Daedalus owns: the ZeroAlloc.Rest interfaces `IGitHubRestApi` and `IAzureDevOpsRestApi`, one attempt per HTTP request as the handler had, rather than `IGitHubReader`, whose methods page up to ten times; and `IApiCalls`, one send interface for the Web API clients. The circuit breaker and the concurrency limiter are dropped: the standard breaker opened only after 100 calls in 30 s, which Daedalus does not reach. Web writes are no longer retried, as GitHub and Azure DevOps writes already were not (amended 2026-12-16, #476).

## Consequences

* A new library project under `src/` sets `IsAotCompatible` and builds clean, unless this ADR is amended to list it.
* Web's exception ends when phase 3.7 publishes it with WebAssembly AOT and zero trim warnings. This ADR is then amended.
* Cronos stays a dependency of `Daedalus.Agents`. Moving to ZeroAlloc.Scheduling would need run-time cron expressions in that library.
* Microsoft.Extensions.Http.Resilience, and Polly with it, left Infrastructure and Web on 2026-12-16 (#476). A new HTTP client declares its policies with ZeroAlloc.Resilience attributes on its own interface.
