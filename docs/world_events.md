# Typed world events and combat

The typed contract is `ICombatRules<TWorld, TCommand>` and
`CommandExecutor<TWorld, TCommand>`. `TWorld` is the game's actual world object;
`TCommand` is a value type with explicit parameters and actor references. Rules
return `CommandResult` and mutate the authoritative roster/enemy objects directly.
There is no dictionary command envelope, runtime argument path, mutation-path
registry or stat synchronization.

`Stage`, `CommitPending`, `Execute`, and `Finish` own a staged invocation.
`InterruptPending` acts before commitment. An invocation executes once, including
when a rule fails after earlier operations have already changed live state.
Finishing releases the request's actor/scene references. `ExecuteImmediate`
resolves an operation already owned by its surrounding event. Ordered
`CommandStep<TWorld, TCommand>` spans share a bounded execution budget and read
conditions against current state.

`CommandSequence<TAction>` takes ownership of a prepared `List<TAction>` by
exchanging it with the producer's spare storage. Its `Preparation` span refers to
that same storage before playback. Advancement waits for the exact current
receipt; stale/duplicate receipts cannot advance it. Actions do not own another
combatant database. `Roster<TId, TMember>` owns active and inactive records;
party changes move those same objects.

`core/Flow/FlowRuntime.cs` executes typed programs against their actual world.
Presentation receipts identify the runtime, cursor and emission directly. Timed
waits use an indexed heap, and signals maintain their actual waiter lists.
Neither completion nor signal delivery scans pending command records. Source
ticks are supplied separately from rendering updates.

The authored automatic subset compiles once through `FlowProgram.Compile` and
`IFlowBindings<TWorld, TPresentation>`. `FlowStateSchema` registers concrete
integer, numeric, boolean and text accessors at load time. Compiled effects and
conditions retain direct accessors, never mutable value tables or string paths.
`IFlowPresentationBindings` binds authored commands into concrete presentation
values. JSON is released after loading. `when`, `sustain`, `pause_when`, `enter`,
`on_end`, automatic start and repeat policy bind to actual typed fields. Changed
fields invalidate only their compiled subscribers; source-clock predicates have
explicit clock subscriptions. Unsupported authored behavior fails at load time.
Xeno binds field and battle presentation to this runtime.

Scalar and indexed integer views bind directly to their owning records. Indexed
search preserves order; indexed writes retain those records and notify view
subscribers only when their value changes. The source random mutation advances
its bound integer seed directly. No sequence or world is materialized on a tick.

`FlowPresentationBatch` begins a transition's commands together. Each awaited
command has an indexed `PresentationReceipt`; non-awaited commands use command
index `-1` and cannot complete a flow. The continuation runs after all awaited
receipts and source-clock delays finish. An authored `wait` binds a whole-tick
duration and uses the same indexed sleep heap; it emits no dummy presentation.
Suspension preserves its remaining duration even when a sibling presentation
finishes. Imported `event.complete` identity handshakes fold behind their actual
awaited instruction; entry without an issuer and foreign owners are rejected.
`IFlowCompletionBindings` attaches imported numeric result mutations to one
concrete result producer. `FlowRuntime.Complete<TResult>` verifies the receipt
before touching the actual world; duplicate/stale results cannot write. Failed
result binding retires outstanding siblings while preserving prior writes.
Result predicates and composite fields still need concrete typed bindings.
Cancellation retires only that cursor's outstanding commands;
a failed retirement still retires its siblings. Receipts from older sequences
or other runtime owners are rejected. All pending masks are allocated at load.

## State and lifetime

A game supplies one typed world and concrete records. Programs bind authored
fields once at load; runtime effects use those accessors directly. Source clocks
advance on the game thread independently of render cadence. Cancellation retires
the affected presentation receipts. Suspending a retained field preserves its
remaining waits; resuming it does not copy or merge campaign state.

There is no property-bag executor, native path interpreter, snapshot transaction
or gameplay worker handoff. Import and save representations are boundaries.
Failures preserve earlier mutations and stop the failing flow; games validate
commands before modifying their owners when atomic admission is required.

## Qualification

Run `dotnet run --project tests/domain/DomainContracts.csproj` from the engine
root. The contracts cover canonical rosters, direct command execution, sequence
ownership, compiled scalar/indexed fields, predicates, lifecycle invalidation,
source delays, presentation batches, exact results and cancellation. Steady-state
allocation checks run against the typed owners after explicit initialization.

Source-clock rig, proximity, Unicode dialogue and audio integration runs through
`scripts/presentation_contracts.tscn`. Render checks use an isolated display.

`FieldScene.DialoguePixelAspect` (default 1) is how wide a dialogue-layer pixel is
shown for its height, for consoles whose screen pixels are not square; the layer
keeps that shape, centred. `SceneManager.SetLoadingImage` takes the same pixel aspect.
