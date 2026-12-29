> **Moved:** Unintrusive Character Titles now lives in the shared [Kenshi Mods by Jame](https://github.com/teppuM/Kenshi-Mods-by-Jame/tree/main/unintrusive-character-titles) repository. Please report new issues on the [shared issue tracker](https://github.com/teppuM/Kenshi-Mods-by-Jame/issues) and find future releases on the [shared releases page](https://github.com/teppuM/Kenshi-Mods-by-Jame/releases).

# Unintrusive Character Titles

Display-only name prefixes, suffixes, and replacement templates (`{$n}`) for your player characters in [MeitouClient](https://meitou.kenshi.wiki), tucked neatly inside the Squads management tab.

Requires MeitouClient 0.27.0 or newer. The original Kenshi ignores this mod.

## What it does

- Adds a **CHARACTER TITLES** button right beside **ADD SQUAD** inside the Squads management tab, keeping the character status panel and right-click menus completely untouched.
- Sets a display-only **Prefix**, **Suffix**, and/or **Replace** template (using `{$n}` to insert the character's regular name) for any of your own player characters, keeping exact typed spacing and showing a live preview as you type.
- Controls where each character's formatted name appears with seven per-character checkboxes: overhead world label, squad bar and lists, character panels, other windows, tooltips, right-click menu, and notices and log.
- Chooses how each character is addressed in dialogue and speech bubbles: **Full** (the whole title), **Prefix only** (everything up to the name, so "Sgt. Moo the Brave" is spoken as "Sgt. Moo"), or **Name only**.
- Includes an **Also apply to** checklist of squadmates so you can apply the same prefix, suffix, or `{$n}` template (or clear titles) across multiple characters in one click, with `*` markers and hover tooltips showing who already has a title.
- Stores formatting per save file keyed by each character's persistent lasting identifier. Underlying character names are never modified, so plastic-surgeon renames automatically update `{$n}` and uninstalling the mod cleanly restores original names.
- Works seamlessly alongside Fiefdom: personal titles appear inside Fiefdom's resident name lists when no active Fiefdom job title applies, and when a resident holds an active Fiefdom job title, Fiefdom replaces the personal title until the job is released (unless **Ignore town job titles** is checked on that character). Applying or clearing a title takes effect immediately even while paused.

## Languages

Works in English, Russian, French, Spanish and Simplified Chinese, following the language the game is set to.

## Installing

1. Download the release zip from [Releases](https://github.com/teppuM/meitou-unintrusive-character-titles/releases) (or subscribe on the Steam Workshop).
2. Extract the `Unintrusive Character Titles` folder into your Kenshi `mods` folder so `mods/Unintrusive Character Titles/Unintrusive Character Titles.mod` exists.
3. Enable `Unintrusive Character Titles.mod` in MeitouClient's mod list.

## Building from source

Requires the .NET 11 SDK and an official MeitouClient 0.27.0 (or newer) release folder:

```bash
dotnet build src/UnintrusiveCharacterTitles.csproj -c Release -p:MeitouBin=/path/to/Meitou-0.27.0-win-x64/
```

## License

Public domain ([The Unlicense](LICENSE)). Fork, modify, or redistribute freely.
