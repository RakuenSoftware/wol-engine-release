<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Event execution

The shared event owner is `FlowRuntime<TWorld,TPresentation>` in `core/Flow`.
Games supply typed world records, authored programs and presentation bindings.
[World events](world_events.md) documents compilation, source clocks, lifecycle,
completion receipts and the direct combat command API.

The runtime updates the actual world on the game thread. Rendering cadence does
not change authored tick durations. Retained scenes suspend their own cursors
and resume with the same campaign records. Failures preserve prior writes and
retire affected presentation; commands validate admission before mutation.

Consuming games supply their own progression policies, thresholds, and story or
battle catalogs without embedding title-specific scenarios in the shared engine.

Run `dotnet run --project tests/domain/DomainContracts.csproj` for independent
event, roster, command, timing and cancellation contracts. Scene and renderer
contracts are separate integration checks.
