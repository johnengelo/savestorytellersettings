# Save Storyteller Settings

A lightweight RimWorld mod that adds named difficulty presets to the **Custom** difficulty panel
on the storyteller-selection screen, plus right-click-to-type editing for any difficulty value.

- **Save / Load preset** buttons inside the Custom panel, opening a dedicated save/load screen
  (save, load, overwrite, rename, delete).
- **Right-click any value** to type it, with `-`/`+` steppers, instead of dragging the slider.
- Fully manual; nothing is applied automatically. Presets are stored in the mod's config, not in
  colony saves.

## Requirements

- RimWorld 1.6
- [Harmony](https://github.com/pardeike/HarmonyRimWorld) (only hard dependency)
- Base game compatible; DLC-agnostic (no DLC types referenced).

## How it works

Two Harmony **transpilers** on `RimWorld.StorytellerUI`, because the Custom panel is drawn inline
with no method seam to postfix:

- `DrawStorytellerSelectionInterface`: inject the Save/Load buttons after the vanilla reset button.
- `DrawCustomDifficultySlider`: wrap the label + slider so each value is right-click editable.

Both fail safe: if their IL anchors aren't found (e.g. after a game update), they log a warning and
leave the method unchanged, the features just don't appear.

## Code overview

Everything lives in `SaveStorytellerSettings/SaveStorytellerSettings.cs`.

### `SaveStorytellerSettingsMod : Mod`
Entry point.
- `Instance`: static handle used by patches/dialogs.
- `settings`: **lazy** property; calls `GetSettings<Settings>()` on first use, never in the
  constructor (a preset's `Difficulty` resolves Defs during load, before the def database exists).
- ctor: sets `Instance` and runs `Harmony.PatchAll`.
- `DoSettingsWindowContents`: the management page: lists presets with Rename/Delete buttons,
  deferring to `PresetActions`.

### `DifficultyPreset : IExposable`
A saved preset: `name` + `Difficulty`. `ExposeData` scribes the name (`Scribe_Values`) and the
difficulty (`Scribe_Deep`).

### `Settings : ModSettings`
Owns the data and **all mutations** (so `Write()` lives in one place):
- `presets`, `HasPresets`, `Find(name)`: case-insensitive lookup.
- `Add(name, values)` / `Overwrite(preset, values)`: clone-in and save.
- `TryRename(preset, newName)`: returns `false` on a name collision.
- `Delete(preset)`.
- `ExposeData`: `Scribe_Collections` deep-saves the list; re-inits to empty on load.

### `DifficultyTools`
- `InstanceFields`: cached reflection over `Difficulty`'s fields.
- `Clone(source)`: fresh `Difficulty` copied field-by-field (auto-covers new vanilla fields).
- `CopyInto(source, dest)`: same copy, in place (used when loading into the page's live object).

### `PresetActions`
Shared prompts used by both the settings page and the dialogs:
- `PromptRename(preset)`: opens `Dialog_PresetName`; rejects duplicate names via `TryRename`.
- `ConfirmDelete(preset)`: `Dialog_MessageBox.CreateConfirmation` → `Settings.Delete`.

### `Patch_StorytellerUI_Buttons`
- `Transpiler`: anchors on `ldstr "DifficultyReset"`, finds the following `brfalse`, and injects a
  call at the branch target (so it runs whether or not the reset button was clicked); moves the
  branch label onto the injected instruction. Loads the `Listing_Standard` and the `ref Difficulty`
  argument (index `DifficultyValuesArg = 3`), then calls `DrawSaveLoadButtons`.
- `DrawSaveLoadButtons(listing, difficultyValues)`: draws the two buttons; opens
  `Dialog_PresetList_Save` / `_Load`.

### `Patch_StorytellerUI_EditableValues`
- `TargetMethods`: both `DrawCustomDifficultySlider` overloads.
- `Transpiler`: swaps `listing.Label(...)` → `CaptureLabel` and `listing.Slider(...)` →
  `EditableSlider`, loading the method's `ToStringStyle` argument (located by type) into the call.
  Returns the method unchanged if no `Slider` call is present (the delegating overload).
- `CaptureLabel`: draws the label (only the `"Name:"` part while editing) and records its rect, a
  stable id, and the number's x-position.
- `EditableSlider`: opens edit mode on right-click of the label rect; otherwise/then draws the real
  slider so the bar still works.
- `DrawEditField`: the `[-] [field] [+]` editor; commits on Enter/click-away, cancels on Esc; reads
  keys before `Widgets.TextField` consumes them.
- `ToDisplay` / `Parse` / `Step` / `ToNative` / `IsPercent`: value↔display conversion (percent
  styles scale by 100); `Step` adjusts by 1 display unit.
- `SplitLabel`: splits `"Name: value"` into the layout prefix and the stable id.
- `LoadArg(index)`: emits the right `ldarg` opcode for the located argument.

### `Dialog_PresetList : Window` (+ `_Load`, `_Save`)
Save/load screen, patterned after `Dialog_FileList`: `QuickSearchWidget`, alternating rows, per-row
Rename/Delete icons, one interact button.
- `DoWindowContents`: the scroll list and row layout (rects laid out right-to-left).
- `DoPresetInteraction(preset)`: abstract; the per-row main action.
- `Dialog_PresetList_Load`: interact = **Load** → `CopyInto` the live difficulty.
- `Dialog_PresetList_Save`: `ShouldDoTypeInField` adds a name field (`DoTypeInField` → `TrySaveNew`);
  interact = **Overwrite** → `ConfirmOverwrite`.

### `Dialog_PresetName : Window`
Small name-entry modal: text field + OK/Cancel, commits on Enter (`OnAcceptKeyPressed` → `Accept`),
rejects empty input.

## Building

```
dotnet build -c Release SaveStorytellerSettings/SaveStorytellerSettings.csproj
```

Targets `net48`; output is written to `Assemblies/SaveStorytellerSettings.dll` (the loaded
assembly). RimWorld references come from the local install + `Krafs.Rimworld.Ref`; Harmony from its
Workshop copy.
