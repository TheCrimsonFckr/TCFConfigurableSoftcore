## TCFConfigurableSoftcore Configurable Softcore

Configurable death-loss rules for SPT. Patches `InRaidHelper` so raid-end restoration
happens before the normal death penalty runs, instead of guessing at raid state from
profile files on disk.

Built for **SPT 4.1.x**. On SPT 4.0.13, use version 1.0.2.

## Details {.tabset}

### Modes

| Mode | Behaviour |
|---|---|
| `Vanilla` | SPT default - lose all equipment on death |
| `KeepEverything` | Nothing is lost on death |
| `KeepGearOnly` | Keep the gear entered with (weapons, armor, pockets/rig/backpack as containers, plus any plates and soft armour fitted to an armoured rig); contents of pockets/rig/backpack are always lost |
| `KeepEntryItems` | Keep everything entered with, including pockets/rig/backpack contents; only items picked up during the raid are lost |

`SecuredContainer` and `Scabbard` are always preserved, matching normal Tarkov rules,
independent of mode.

### Profile rules

`ProfileOverrides` maps a profile id (the filename, minus `.json`, under `user/profiles/` on
the server) to a mode for each map. Every time the server starts, any profile not already
listed is added with every map set to `Vanilla`, named in a comment above it. Fika headless
profiles (`headless_...`) are left out. A profile that is deleted stays in the file until you
remove it.

A map left out of a profile's `Maps`, and any profile not listed, uses `DefaultMode`:

```jsonc
"DefaultMode": "Vanilla",
"ProfileOverrides": {
  // TheCrimsonFuckr
  "68abf1e2c9c2a1f4b5d6e7f8": {
    "Maps": {
      "laboratory": "KeepEverything",
      "factory4_night": "KeepGearOnly",
      "shoreline": "Vanilla"
    }
  }
}
```

Map ids: `bigmap`, `woods`, `factory4_day`, `factory4_night`, `interchange`, `rezervbase`,
`shoreline`, `laboratory`, `lighthouse`, `tarkovstreets`, `sandbox`, `sandbox_high`,
`labyrinth`, plus any map another mod adds to the server (Manimal's Icebreaker adds
`icebreaker`). Mods that rework an existing map, such as the Interchange expansion, keep its
id. Keys are matched case-insensitively.

A map added by a newly installed mod is added to every profile already listed, set to
`DefaultMode` - the mode those profiles were already getting there.

Rules from 1.x (`"Mode"` plus `true`/`false` maps) are converted when the server starts: a map
set to `true` gets the rule's `Mode`, one set to `false` gets `DefaultMode`, and a rule with no
maps gets its `Mode` on every map.

The server rewrites `config.jsonc` when it adds a profile or converts a rule, so comments you add
yourself are not kept.

### Settings

`PreserveFoundInRaid` (default `false`): SPT clears the Found in Raid flag from everything in
the post-raid profile on death (`InRaidHelper.RemoveFiRStatusFromItems`), independent of what
this mod protects from deletion - so without this, an item kept via `KeepEverything`/
`KeepEntryItems` still loses its FiR tag. Set `true` to skip that stripping for raids this mod
is actively restoring gear for, so kept items stay flea-sellable as if you'd extracted with them.

`NotifyPlayer` (default `true`): sends an in-game system mail whenever this mod actively
restores gear - shows up as the normal SPT mail notification (popup + sound), with text
summarising the mode and how many items were kept. There's no client mod, so this - a mail
message via `MailSendService.SendSystemMessageToPlayer` - is the closest thing to a toast
notification a server-only mod can send. Set `false` to go back to silent.

`StripInsuranceForKeptItems` (default `true`): removes kept items from the profile's
`InsuredItems` list so insurance doesn't also mail back a duplicate of anything this mod
already restored. Applied both ahead of raid-end insurance processing (predicted keep-list,
to avoid a noisy but harmless "unable to find insurance details" log per item) and again as a
fallback when gear is actually restored. Set `false` to let insurance process kept items
normally (risking a duplicate return).

### Configuring

1. Start the server once with the mod installed. That creates
   `SPT_Runtime\user\mods\TCF-ConfigurableSoftcore.Server\config.jsonc`, with every profile on the
   server listed - the download doesn't include it.
2. Close the server and edit that file in Notepad, Notepad++ or VS Code (not Word - curly quotes
   break it).
3. Start the server and check the console for
   `[ConfigurableSoftcore] Loaded. Enabled=True DefaultMode=Vanilla ProfileOverrides=3`.
   The settings are only read at startup.

TCFModManager's Configs page shows this file as a form, with a dropdown for each mode, using the
`config.schema.json` that ships with the mod.

If the file can't be read, the mod logs a warning naming the line and column, and uses the
default settings until it's fixed. Common causes:

- A missing comma between settings, or an extra `{` or `}`.
- A misspelt mode - only `Vanilla`, `KeepEverything`, `KeepGearOnly` and `KeepEntryItems` work.
- `ProfileOverrides`, or the same profile id or map, appearing twice.
- A profile id that doesn't match a file name in `SPT_Runtime\user\profiles` (without `.json`).

For the same mode on every profile and map, delete the profiles' map entries and change only
`DefaultMode`. A complete file with one profile:

```jsonc
{
  "Enabled": true,
  "Debug": false,
  "PreserveFoundInRaid": false,
  "NotifyPlayer": true,
  "StripInsuranceForKeptItems": true,
  "DefaultMode": "Vanilla",
  "ProfileOverrides": {
    // TheCrimsonFuckr
    "68abf1e2c9c2a1f4b5d6e7f8": {
      "Maps": {
        "laboratory": "KeepEverything",
        "factory4_night": "KeepEverything"
      }
    }
  }
}
```

### How it works

SPT 4.1 no longer lets a mod replace `InRaidHelper` through DI (its methods aren't virtual),
so the mod uses Harmony patches through SPT's own `SPTarkov.Reflection` patching
(`src/ConfigurableSoftcore.Server/Patches`). The work itself is in `SoftcoreDeathService`
(`src/ConfigurableSoftcore.Server/Services`).

Before `InRaidHelper.SetInventory` runs, the mod compares the pre-raid server profile (still
holding entry-state gear at that point) against the post-raid client profile, restores whatever
the configured mode says should survive, and marks those item ids protected. In place of
`InRaidHelper.DeleteInventory`, it then only removes items that weren't marked protected.

Neither of those receives the raid's map name, so a patch on
`LocationLifecycleService.HandlePostRaidPmc` captures it first and hands it over via
`RaidMapState`.

### Console logging

Every time this mod actively restores gear on death, it logs one line at Info level (visible
in the server console by default, no config needed): session id, map, mode, and item count.
Set `Debug: true` for a second, more detailed line per event (FiR-preservation and
notification state) plus map-capture logging.

### Known limitations (v1)

- None currently tracked. Insurance interaction on kept items is handled by
  `StripInsuranceForKeptItems` (default `true`) - see above.

{.endtabset}
