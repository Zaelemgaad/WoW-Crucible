# Crucible Playtest

Use one checkout on the current branch and one published WoW Crucible.exe. Run the repository test script in place. Keep checkpoints in Git. Do not retain extra executables or backup trees. The diagnostic client and server stay independent processes under one session.

## Available now

In **Server & SQL → Playtest**, select the installed server, client Data directory, executable and ordered MPQ list. Check session reads the configured world database name, matching PIDs and eight DBC key sets. The last listed provider wins. Matching IDs say nothing about different values, SQL overlays or loaded client code. See [the CLI guide](CLI-REFERENCE.md) for automation.

**Watch running pair** attaches to exactly one local world process and one client by executable path. Start times and exit codes appear on the timeline. Detach releases handles. It does not stop processes, change SQL targets, redirect login or create a sandbox. Treat the current realm as live.

## Next milestones and acceptance criteria

1. **Isolated launch.** Use a disposable test database and explicit loopback endpoints. Verify actual database identities, realm routing, resource paths and port ownership before starting anything. Refuse a live target or occupied endpoint. Launch only missing session-owned components in dependency order. Wait for world readiness before client launch. Save and confirm before controlled shutdown. A client crash must leave world state inspectable. Support reconnect and independent client restart.
2. **Debugging.** Correlate server decisions, client events, Lua errors, build IDs and active MPQ providers by session and time. Capture the last successful event, exit code and crash report path. Redact secrets. Compare the same scenario in the edited CoA client and optionally Benilla. Benilla remains paused and optional.
3. **Class authoring.** Complete the field map below. Require a fresh character and a relog on the test realm before publishing. Validate stock classes with the same native ID separately.
4. **In-game world editing.** Start with selection and read-only tile, placement and collision inspection. Then add bounded height brushes, doodad placement, move, rotate and delete, and collision visualization and edits. Reuse Crucible ADT tools and selection IDs. Keep edits in a session change set with undo, redo and review. Rebuild affected terrain, collision and navigation data, including neighbor seams, before testing movement, line of sight and pathfinding. Reject stale tile revisions. Explicit promotion only. Leave full map creation and large-scale workflows in Noggit.

## Benilla diagnostic client candidate

The Onixaz stock build tested by the owner on December 19, 2026 matches the Linux buildbox Windows release byte for byte. The buildbox worktree and local Onixaz checkout both point at [3183c5a1](https://github.com/Onixaz/benilla-wotlk/tree/3183c5a18c7983f98efd1e98c002c1d354e874d9). The SHA-256 of the executable is `c18ff30dc6cb7c01ed526a1d75cc8b7dca9cc0096c2551d287a2f2a5ab244f7a`. This line targets 3.3.5a build 12340 exclusively. Keep the stock install unchanged for comparison. Faster loading remains an observation. Compare cold and warm runs on the same account, map, addon set and asset stack before attributing it to the engine.

Use this checkout for the first diagnostic-client feasibility tests. The triangle picker in `crates/benilla-world/src/interact/pick.rs` and retained geometry support in `static_gx/pick.rs` are starting points for selecting world objects. Confirm placement IDs, collision queries and terrain streaming before adding edits. The existing CoA fork contains custom creation and Lua bindings absent from this stock build. Port those deliberately, verify class identity and packet support against Convergence, then compare stock and custom behavior. Do not copy the old engine over the new baseline.

## Dedicated Empty class

Convergence reserves logical slot 42 (curriculum 7, native classless transport slot 10). Ordinary Hero stays at 10. Only an explicit tagged selection may create Empty. Keep this choice separate from the generic New class action. Stock DBC export cannot represent logical slot 42. Never export it as class 10.

The server starts Empty at level 2 on Inevitable Future (map 967, teleport 113). It picks eight unique direct attacks from a twelve-spell pool once and persists them. This permanent ghost has no dead-casting exception. Reject cross-map movement and resurrection, and restore ghost state and map restrictions before entering the world. Test initial creation, the actual login map and class packet, failed revival and teleport, a second login and an unchanged spell set. Test a normal Hero separately.

## Class contract

| Layer | Authoring and verification |
|---|---|
| Identity | Separate unique logical ID, native client slot, curriculum and token. Reject collisions and unsupported masks. Current stock export supports IDs 1–31. Never truncate extended IDs or shift them into a stock mask. |
| ChrClasses | See [Class Studio](CLASS-STUDIO.md) for the blank field map. Preserve unknown data on existing rows. Verify actual schema and locale handling for each target build. |
| Creation | Explicit race and sex combinations, outfit preview, equipment slots, spawn, faction, level stats, starting actions, trainer and spells. Missing server data blocks release. |
| Abilities | Map skill lines, proficiencies, spell families, talent masks, ranks, costs, resources and handlers. Check for foreign spells at creation, level-up and relog. |
| Presentation | One identity resolver per unit for creation, roster, paper doll, portraits, targets, tooltips, spellbook, class colors and resources. Verify the icon asset and texture coordinates on each surface. |
| Regression | Test a fresh blank class, an intentionally copied class, a normal Mage and Wizard in the same session. Inspect persisted identity, packet data, UI labels and combat behavior independently. |

## Benilla model preview feasibility

The Onixaz client builds an equipped character independently of the live player in crates/benilla-app/src/portrait/dressup.rs. The portrait module already provides an off-screen camera and lighting. Its entity assembly and materials are internal Rust and Bevy components. Crucible currently uses its own M2 preview.

For a prototype, extract a shared render interface that accepts a resolved client asset source, display IDs, race, sex, equipment slots, pose and camera settings. Return an off-screen image to the editor. Keep patch order consistent with the linked client and verify hand attachments, geosets, materials and animations against in-game screenshots before replacing the viewer. Preserve single-executable distribution and keep game assets local.

## Open Convergence regression

Wizard uses logical ID 40 and native Mage slot 8. The reported character has Wizard abilities and starter gear, with Mage labels and icons. The native UnitClass adapter only changes the name for the literal player unit and retains the native token. Check the deployed class adapter, character state arrival and each consuming UI path. Preserve real Mage behavior.

The installed CoA archive list was checked on December 19, 2026. The character sheet, paper doll, unit frame and tooltip scripts resolve from `patch-B.MPQ`. The sheet reads `UnitClass("player")`, takes its portrait from `UnitSpecAndIcon` and looks up color by the native file token. A name-only change cannot fix all three. The RealmClasses archive supplies SharedConstants and the Remix archive supplies ClassResources. Recheck these providers after patch updates.

The resource bar reads ordered slot auras 1600020–1600024 and readiness 1600025. Trace a load, combination, clear, cast, relog and combat transition from server queue through aura serialization to the actual client event and returned stack values. The Lua test doubles assume the fourth return value is stacks. Confirm that contract in the running client. Anchor the bar to the active frame geometry. No frame polling or predicted queue. The live fix is still open.
