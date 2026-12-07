# Canonical active and inactive rosters

`Wol.Engine.Party.Roster<TId,TMember>` owns the actual member objects in its
`Active` and `Inactive` banks. The game defines record fields, identity and
availability policy. `Get` and `TryGet` resolve the same records in either bank.

`AddInactive` rejects duplicate identities. `SetActive` accepts ordered IDs,
validates capacity, duplicates and missing members before changing membership,
and moves the same objects. `Activate` and `Deactivate` move one record. Empty
active membership is supported; game rules decide when it is legal.

Encounter party slots reference these records. They own placement, targeting
and turn presentation, while stats, equipment, resources and progression remain
on the canonical member. Enemies belong to the encounter. Ending combat retires
encounter effects and presentation; it does not merge character copies.

Retained fields and combat share one world on the game thread. Save loading
validates imported data before replacing the campaign owner. JSON reference
descriptors and runtime path-based aliases are not part of the roster API.

Run `dotnet run --project tests/domain/DomainContracts.csproj` for membership
identity, ordering, capacity, rejected inputs and zero-allocation changes.
Game integration checks must also verify that field effects, battle commands,
results and saved resources address those same records.
