# Class Studio (Classes & talents)

Open **Classes & talents** in the tool list, or run `"WoW Crucible.exe" --class-studio`.
Class Studio creates classes, edits and merges their talent trees, previews them like
the in-game talent frame, checks them and exports them to the standard 3.3.5 tables
and AzerothCore SQL. It is part of the app itself; it needs no browser component.

## Client library

Link a client in **Client & server setup**. Choose **Import everything** for classes, talents, spells, item tables and icons, **Tables only** for the data alone, or **No thanks** to skip it. Crucible remembers the choice per client. Open **Classes & talents → Client library** to revisit it, open a table or import missing files. The import reads the client archives and leaves existing local edits in place.

Tables live under Config/ClassStudio/Libraries and PNGs under Config/ClassStudio/Artwork beside the executable. The library works offline. The icon picker searches saved names. If a texture is unavailable, check import-notices.txt in the client library folder. Game data and artwork stay out of Git and published packages.

For CoA custom classes, new designs read specialization names and positions from ChrSpecs and CharacterAdvancement. Existing drafts keep their current layout. The editor can display wider graphs. Standard Wrath export still requires a four-column layout and does not write CoA advancement graphs.

## Drafts, undo and game data

- **Your classes** on the left lists your drafts. Each draft is one JSON file in
  `Config\ClassStudio`, written after **every** change, so closing the app or a crash
  never loses work. **Save a copy…** writes the design to a file you choose.
- **Undo / Redo** (Ctrl+Z / Ctrl+Y) step back and forward through every change of the
  open class, with the change named in the tooltip.
- **Game data…** chooses the DBC folder Class Studio reads (a `dbc`, `data\dbc` or
  `DBFilesClient` folder, or a server/client folder holding one). It prefers the linked client library, then the
  configured server DBC folder. With game data, spell names, spell
  text and icons are shown, existing classes can be copied, and the checks cover
  missing spells and icons.
- The first time Class Studio opens, it brings along the class drafts of the earlier
  web Class Studio from `Config\class-studio.json` (`twc.class.*` and realm drafts).
  That file is left as it was.

## 1. Create a class

**New class** starts with three empty trees and suggests an unused ID from 12 through 31 when available. Choose a unique token, races and proficiencies explicitly. Blank is the default source. It rejects occupied IDs and starts without copied class data. The source selector allows intentional template copies. **Start from a class** copies a class from the
selected game data, including its trees, talents, requirements, spells, proficiencies and races.
A clean installation supplies no stock classes or game artwork. **Import icons…** selects a local
client and refreshes saved drafts. New imports use that client automatically. PNGs stay beside the
drafts under `Config/ClassStudio/Artwork`, separated by client, and work offline. The portable
executable and exported class JSON do not include those images. **Import file…** opens a Class Studio
design, a talent file exported by the earlier web Class Studio, or its
`class-studio.json`.

The **Class** page holds the identity: name, class token (ChrClasses file name, such as
`TEMPLAR`), class ID (1–31, because class masks are 32 bits; the page says whether the
ID is free or which class it changes), the class to copy new rows from, the power type,
the races that can play it, and armour and weapon proficiencies.

The **Spells** page lists the abilities the class learns outside its talents: spell,
level, and whether new characters start with it. **Copy spells from a class** adds a
game-data class's spells.

## 2. Edit talent trees

The **Talents** page shows every tree side by side, drawn like the in-game frame (four
columns, eleven rows, the tree's background, rank counters and requirement arrows).
The trees shrink to fit the pane, so nothing scrolls.

- Click a talent to edit it on the right: name, icon, number of ranks, row and column,
  the talent it requires and at what rank, the Talent.dbc ID, and for each rank its
  spell and text. A spell from the game data fills in its text and icon; the panel
  shows the text as the game renders it.
- Drag a talent to another cell to move it; dropping it on a talent swaps the two.
- Double-click an empty cell, or select it and press **+ Talent**, to add a talent.
  Delete removes the selected talent and any requirements on it.
- Click a tree's name to rename it, set its icon, background, TalentTab ID and
  spellbook skill line, move it left or right, or remove it. **+ Tree** adds one.
- A rank without a spell is fine while designing: the export creates a passive
  placeholder spell for it.

## 3. Merge and overhaul

The **Merge talents** page takes talents from another of your classes, a game-data
class or a stock Wrath class, into one tree of this class (or a new tree):

1. Choose where to take talents from and select them (Select all takes a whole class).
2. Choose the tree to put them into.
3. Choose what happens when the class already has the same talent: keep the existing
   one, replace it with the incoming one, or keep both.

The same talent means the same spell, the same spell under another ID or rank (same
spell name in the game data), or the same talent name. Talents whose cell is taken move
to the nearest free cell in the same row, then lower rows. A requirement comes along
when the required talent does; otherwise it is removed and reported. **Preview** shows
the result without changing anything; **Merge selected talents** applies it as one
undoable change. Each merged talent remembers where it came from.

Rebalance afterwards on the Talents page: change ranks, move talents between rows,
and use the preview and checks below.

## 4. Preview

**Preview points** on the Talents page turns the trees into the in-game frame: left
click spends a point, right click takes one back. A row unlocks after 5 points in the
rows above it, requirements must be met first, and a point cannot come back while a
talent below still depends on it. Borders show what can be learned (green) and what is
complete (gold).

## 5. Check

The **Check** page (its tab shows the error count) lists:

- errors, which stop an export: two talents in one cell, cells outside the frame, rank
  counts outside 1–9, duplicate Talent IDs or TalentTab IDs, one spell used by two
  talents or two ranks, spells that are not in the game data, requirements on missing
  talents, on talents in another tree, below the talent, above the required talent's
  rank count, or in a loop, and an invalid class token or ID;
- warnings: rank gaps (ranks without spells), unreachable rows (fewer points above a
  row than it needs), missing icons, more than three trees, empty trees, and class
  spells that are also talent ranks.

Double-click an issue to see its talent in the tree.

## 6. Export

The **Export** page starts from a DBC folder, which it only reads, and writes the
tables that change into another folder:

| Table | What is written |
| --- | --- |
| `ChrClasses.dbc` | Blank rows start at zero. The editor sets ID, three English names, token, power, spell class set, flags, cinematic sequence and expansion. Field01, pet token, other locales and locale flags stay zero. |
| `TalentTab.dbc` | One tab per tree: name, icon, class mask, order and background. The class's own tabs are reused; tabs it no longer uses lose the class (a tab left with no class is removed). The tabs are put in tree order, because the client lists them in file order. |
| `Talent.dbc` | Every talent: tab, row, column, the spell of each rank, requirement and rank, and the original flags. Each tree's rows stay together. |
| `Spell.dbc` | A passive placeholder with a dummy aura (blank designs use the authored spell class set unless a spell template is explicitly requested) for each rank without a spell, with the talent's name, rank and text and icon; edited names, text and icons of existing talent spells (option). A description that renders to the same text as the stored template is left as the template. |
| `SpellIcon.dbc` | An entry for an icon that is not there yet. |
| `SkillLineAbility.dbc` | Spellbook rows for new spells and class spells; talent spells the class no longer has lose the class. |
| `SkillRaceClassInfo.dbc` | The armour and weapon proficiencies. |
| `CharBaseInfo.dbc` | The race/class pairs of the character screen. |

Blank exports are drafts. They have no inherited starting positions, action bars or base stats. Supply those server records before attempting character creation. Only an explicitly selected template copies these rows for a new class. The SQL script sets the starting spells
(`playercreateinfo_spell_custom`) and, with a trainer ID, the class trainer's spells
(`trainer_spell`, each rank requiring the previous one). Talents need no SQL: the server
reads the same `Talent.dbc` and `TalentTab.dbc` as the client, so copy the exported DBC
files to the server's `data\dbc` folder and into a client patch.

With **Keep the IDs**, the talent, tab and spell IDs an export allocates are stored in
the design, so the next export writes the same rows. Exporting an unchanged class
writes no table.

## Command line

The same model is available without the app:

```text
"WoW Crucible.exe" class list <dbc>
"WoW Crucible.exe" class import <dbc> <class-id> --out=<design.json>
"WoW Crucible.exe" class icons <client-root> [--refresh]
"WoW Crucible.exe" class import-file <talents.json|class-studio.json> --out=<folder-or-design.json>
"WoW Crucible.exe" class validate <design.json> [--dbc=<dbc>]
"WoW Crucible.exe" class export <design.json> --dbc=<dbc> --out=<folder> [--trainer=<id>] [--keep-ids]
"WoW Crucible.exe" class compare <dbc-a> <dbc-b> --class=<id> [--by-position]
```

`compare` lists the differences in one class's ChrClasses, TalentTab, Talent and talent
spell rows between two DBC folders; `--by-position` matches talents by tree and
position, compares what the talent frame shows, and lists ID-only differences last.

## Verified

- All ten stock 3.3.5 classes (the Ac-Web stock DBC folder) import and export with no
  table change.
- The Remix Templar deployed in the Tempest client (class 2, 71 talents in Divine,
  Aegis and Judgment) imports and exports with no table change.
- Re-created from the talent file it was designed with (`talents-v6.json`), with the
  same decisions as its build script (class 2, its three tab IDs, the eight active
  spells, and the Divine Guardian requirement removed, which the check flags as an
  error on its own), all 71 positions, names, ranks, requirements, icons and spell names
  match the deployed client. The differences are the four descriptions its build script
  rewrote by hand, the allocated IDs of new talents and placeholder spells, and stock
  spell descriptions it replaced with rendered text where Class Studio keeps the
  template.

Checks: `dotnet run --project tests/WoWCrucible.Core.Tests -- --class-studio` (model,
import, checks, merge, undo, drafts, export) and
`dotnet run --project tests/WoWCrucible.Desktop.Tests -- --embedded-studio` (the page
in the app, headless).

## The earlier web Class Studio

The earlier editor in `src/WoWCrucible.ClassStudio` (an HTML page shown through
WebView2) is no longer part of the app. Its realm and CoA
advancement readers remain in the core library (`ClassStudioDataService`,
`CoAClassStudioSource`) and are covered by the core tests; full spell rows are edited in
**Client data tables** (Spell editor).
