# WoW Crucible

**A desktop editor for World of Warcraft private-server projects.**

Build talent trees, edit game data, work with models and textures, and prepare
client patches in one application. Crucible runs locally on your PC.

## What can I edit?

| I want to… | Open… |
| --- | --- |
| Create classes, edit, merge and preview talent trees | Classes & talents (Class Studio) |
| Change items, NPCs, quests or other server records | The matching editor, or Database tables & queries |
| Edit spells and other client data records | Client data tables (DBC / DB2) |
| Work with appearances | Model viewer or Textures (BLP) |
| Edit terrain and world placements | Maps & terrain |
| Inspect client files or build a patch | Client files & releases, or Archives & patches (MPQ) |

**Start with Client & server setup**, then choose a tool from the tool list on the
left (or **Editors**, or **Ctrl+K** to find any command). **File → Open…** picks the
right editor for a file. Everything you open stays in a tab. Status and errors appear
in the status line at the bottom. **View** sets the theme (dark, light or Windows) and
the size of text and controls (110% by default); **Layout** chooses the panels and
bars you see, and **F6** switches to an editor-only view and back. The window
remembers its size and position.

## Run it

On Windows, install the **.NET 10 SDK**, clone this repository, then run this
command from its folder:

```powershell
dotnet run --project src/WoWCrucible.Desktop/WoWCrucible.Desktop.csproj
```

Bring your own client files and server data. The published app is one file,
`WoW Crucible.exe`; run it with no arguments for the app, or with a command for the
[command line](docs/CLI-REFERENCE.md).

## What should I know first?

Crucible is under active development. **WotLK 3.3.5a is the main tested target**;
other versions and custom cores have different levels of support. Check the
[compatibility guide](docs/COMPATIBILITY.md) for your project. Keep backups and
review changes before applying them to a live server or client.

## More detail

- [Extended README](README-EXTENDED.md) — full feature list, commands and build details
- [Playtest, class identity and in-game editing roadmap](docs/PLAYTEST.md)
- [Class Studio guide](docs/CLASS-STUDIO.md)
- [Opening files and editing items / quests](docs/EDITOR-FIELDS.md)
- [UI test results and known coverage gaps](docs/GUI-AUDIT.md)
- [Report a bug or request a feature](https://github.com/Zaelemgaad/WoW-Crucible/issues)
- [Contributing](CONTRIBUTING.md)

Independent community project; not affiliated with Blizzard Entertainment.
No Blizzard game data is distributed. [MIT license](LICENSE); bundled libraries
retain their own licenses.
