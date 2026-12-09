# Enzyme Quick Layers for Rhino

A compact **Quick Layers palette for Rhino 8 and 9**, inspired by Archicad's Quick Layers. Hide, lock or isolate the layers of whatever you have selected in one click, without opening the full Layers panel.

<p align="center"><img src="assets/icon.png" width="96"></p>

## Features
- **Hide / Lock**: the layers of the selected objects.
- **Isolate**: show only the layers of the selection and hide everything else.
- **Lock others**: lock every layer except those of the selection.
- **Show all / Unlock all / Invert visibility**
- **◀ Previous**: step back through the layer states before each Quick Layers action (up to 30 steps per file). This is separate from Rhino's Undo, so it isn't lost among your modelling steps.
- **Compact layer list** with on/lock toggles and colour swatches. Ticking a box on several picked rows changes all of them. Double-click a row to make that layer current.
- **Filter**: search by name, or tick **Selection only** to list just the layers of the selected objects.
- **Layer States**: restore, save and delete Rhino's named Layer States from the palette (on/off and lock; optionally the current layer too).
- **Suspend groups** (like Archicad's Alt+G): with nothing selected, every group is suspended so objects can be picked one by one; with a selection, only the groups of the selected objects are suspended. Ctrl+Shift+click picks one object inside a group, so you can suspend just that group. **Resume** works the same way. Suspended groups are listed in the palette; double-click one to restore it.
- **Right-click menu**: make current, select objects, isolate, lock others, show/hide, lock/unlock, expand/collapse all.

Sub-layers are handled the way Rhino does it: isolating a sub-layer keeps its parents on, and each sub-layer's own on/lock setting is remembered when a parent is turned off.

## Install
**Package Manager (recommended):** in Rhino, run `_PackageManager`, search for **EnzymeQuickLayers** and click Install.

**Manual:** download the `.rhp` from [Releases](../../releases) and drag it onto Rhino.
- `EnzymeQuickLayers-net7.0.rhp`: Rhino 8/9 on Mac, and on Windows (default runtime)
- `EnzymeQuickLayers-net48.rhp`: Windows with Rhino set to the .NET Framework runtime

## Usage
Run `EnzymeQuickLayers` to open the palette, then dock it wherever you like.

The palette buttons act on the **layers of the selected objects**. If nothing is selected, they act on the **layers picked in the list**. Run from the command line with nothing selected, they ask you to pick objects.

### Commands (for keyboard shortcuts)
| Command | Action |
|---|---|
| `EnzymeQuickLayers` | Open the palette |
| `EnzymeQLHide` | Hide layers of selection |
| `EnzymeQLLock` | Lock layers of selection |
| `EnzymeQLIsolate` | Show only layers of selection |
| `EnzymeQLLockOthers` | Lock all other layers |
| `EnzymeQLShowAll` | Turn all layers on |
| `EnzymeQLUnlockAll` | Unlock all layers |
| `EnzymeQLInvert` | Invert layer visibility |
| `EnzymeQLPrevious` | Back to the previous layer state |
| `EnzymeQLSuspendGroups` | Suspend all groups, or the groups of the selection |
| `EnzymeQLResumeGroups` | Resume all suspended groups, or those of the selection |
| `EnzymeQLToggleGroups` | Suspend or resume, depending on the current state (bind to Alt+G for the Archicad shortcut) |

To bind one, go to *Rhino Settings › Keyboard* (Windows) or *Settings › Keyboard* (Mac) and enter for example `_EnzymeQLIsolate` as the macro.

## Notes
- The current layer can't be hidden or locked in Rhino. When an action would hide or lock it, another visible layer becomes current (one of the selection's layers, if possible).
- **Invert** keeps a parent layer on when one of its hidden sub-layers is turned on, so that parent's own objects stay visible.
- **How Suspend groups works:** Rhino has no switch that turns groups off, so suspending takes the objects out of their groups and records each membership on the object. Resume puts them back in the same order (nested groups are kept). The record is saved in the .3dm, so you can save, close and resume later. Objects created while groups are suspended stay ungrouped. Copies of a suspended object carry its record, so on Resume they join the original's group. Ctrl+Z undoes a suspend or resume.
- Archicad's per-layer wireframe toggle has no Rhino equivalent and isn't included.

## Build from source
Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).
```bash
dotnet build plugin/EnzymeQuickLayers.csproj -c Release   # builds net48 + net7.0 .rhp files
```

### Releasing
Bump `version:` in `yak/manifest.yml` (and `<Version>` in the `.csproj`), then push to `main`. When that version has no GitHub Release yet, the GitHub Action builds the plugin, creates the release with the `.rhp` files and the `.yak`, and publishes to the Rhino package server using the `YAK_TOKEN` secret, set at ENZYME-APD organisation level (create it with `yak login --ci`).

## Contributing
Issues and pull requests are welcome.

## License
[MIT](LICENSE) © Enzyme APD. Developed by [Enzyme Digital Solutions](https://github.com/ENZYME-APD).
