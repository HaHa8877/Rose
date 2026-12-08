# Quickstart: Local Skin Swapper

**Feature**: 006-local-skin-swapper

Everything below is run from `D:\cslol\_repo\Rose`. Paths assume the current layout.

---

## 1. Build the injector

```powershell
$src = 'D:\cslol\_repo\Rose\cslol-bridge\injector'
$out = "$env:TEMP\rose-build"
New-Item -ItemType Directory -Force -Path $out | Out-Null
Copy-Item "$src\runtime\*.dll" $out -Force

& C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:exe /platform:anycpu `
  /optimize+ /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /out:"$out\RoseCslol.exe" `
  "$src\RoseCslolPaths.cs" "$src\RoseCslolBanks.cs" "$src\RoseCslolSound.cs" `
  "$src\RoseCslolWad.cs" "$src\RoseCslolHashIndex.cs" "$src\RoseCslolSuspend.cs" `
  "$src\RoseCslolInjector.cs"
```

**Order matters** if you ever add a dependency cycle: leaf types first, `RoseCslolInjector.cs`
last. `ZipFile` needs both compression references; without them you get `CS0246` on
`ZipFile`, not a runtime error.

C# 5 ceiling: no `out var`, no `out _`, no string interpolation, no expression-bodied members.

## 2. Deploy

```powershell
$dst = 'D:\cslol\Rose\_internal\rose-cslol'
# Rose may hold the exe open: rename first, copy second.
if (Test-Path "$dst\RoseCslol.exe") {
    Move-Item "$dst\RoseCslol.exe" "$dst\RoseCslol.exe.old-$(Get-Date -Format yyyyMMdd-HHmmss)"
}
Copy-Item "$env:TEMP\rose-build\RoseCslol.exe" $dst -Force
Copy-Item "$env:TEMP\rose-build\*.dll" "$dst\runtime\" -Force
```

Delete `RoseCslol.exe.old-*` before packaging — the installer copies the whole directory, and
an `old` copy silently ships 100 KB of dead weight (and breaks `probe-footprint.ps1`).

## 3. Prove P1 (no table, no removed tools)

```powershell
# The two files must be gone from the install.
Test-Path 'D:\cslol\Rose\_internal\rose-cslol\hashes.game.txt'          # False
Test-Path 'D:\cslol\Rose\_internal\rose-cslol\wad-extract.exe'          # False
Test-Path 'D:\cslol\Rose\_internal\rose-cslol\wad-make.exe'             # False

# A real build must still work.
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --test 266 266033
# expects: soundfix: paired Aatrox skin 33 ... and an overlay under overlay-cache\266\266033
```

If the build fails with `STATUS_DLL_NOT_FOUND` you removed `cslol-dll.dll`, not the table. That
misreading cost a day once; the table is not a dependency.

## 4. Prove P2 (the pause)

```powershell
# Start the game, then:
& "$env:TEMP\rose-build\RoseCslol.exe" --test 64 64072
Select-String -Path "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" -Pattern 'suspend: ' | Select-Object -Last 4
# expects a paused line and a resumed line with a duration, in that order, same pid
```

Without elevation you should see `suspend: not pausing, not elevated` and a *successful* build —
the pause is an optimisation, never a precondition.

## 5. Prove P3 (the name)

```powershell
& "$env:TEMP\rose-build\RoseCslol.exe" --name-report 107 107008
# expects JSON: locale, entryKey, text, cacheKey, mergedArchive, verified:true
```

Then read the merged archive back:

```powershell
& "$env:TEMP\rose-build\RoseCslol.exe" --wad-read `
   "$env:LOCALAPPDATA\Rose\cslol-bridge\overlay-cache\107\107008\DATA\FINAL\Localized\Global.zh_CN.wad.client" `
   'data/menu/en_us/lol.stringtable'
```

The reported `sha256` must differ from the game's own table, and `--name-check` on the produced
archive must find the requested text.

## 6. Full regression

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\bugs\run-all.ps1
# target: probes: 15 passed, 0 failed
```

Probes that touch the running launcher skip themselves when it cannot be stopped
(`Clear-ToolHolders` returns false because Rose is elevated). A `SKIPPED` line is not a pass —
re-run with the launcher closed before believing a green.

## 6a. The diagnostic commands

The injector grew eight read-only commands while this work was underway. Each prints one JSON line
and none of them touch the overlay, the live folder or the caches (`readOnly` in `Main`).

| Command | Answers | Exit |
|---|---|---|
| `--wad-info <wad\|champ>` | entry count, `tocStart`/`tocEnd`, parse cost, whether zstd loaded | 0 |
| `--wad-read <wad\|champ> <rel>` | one entry decoded, with `via:"computed"` or `"table"`, sha and head bytes | 0 / 3 missing / 4 decode |
| `--wad-dump <wad\|champ> <rel> <out>` | writes the raw entry to a file (stringtable is 22 MB) | 0 / 2 / 3 |
| `--pair-check <events.bnk> <audio.bnk>` | whether an events bank addresses every media id of an audio bank | 0 / 4 |
| `--pair-check-wad <wad\|champ> <evRel> <auRel>` | the same question about two entries inside one archive | 0 / 3 / 4 |
| `--sound-report <champ> <skin>` | the pair verdict plus marker state without building anything | 0 ok/same / 4 untouched / 2 cannot answer |
| `--footprint` | install, index, work, live, overlay-cache, skins, classic — each against its budget | 0 |
| `--sleep-worker <ms> <beat>` / `--suspend-selftest <pid> <ms> <hold>` | test doubles for the pause; not for users | 0 / 3 |

`<wad|champ>` takes a path, a champion name (`Aatrox`), or a language wad (`Global.zh_CN`), which is
looked up under `DATA/FINAL/Localized`.

## 7. Package

```powershell
Remove-Item 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe.old-*' -Force -ErrorAction SilentlyContinue
powershell -NoProfile -ExecutionPolicy Bypass -File .\cslol-bridge\setup\build-inno.ps1 `
  -SrcRoot D:\cslol\Rose -OutDir D:\cslol\_pack -Version 1.5.10
```

Then verify the install, not the archive:

```powershell
Start-Process 'D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe' -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/DIR="C:\Temp\rose-check"'
# then: the C1 file set exists, total ≤ 290 MB, --wad-info answers, uninstall leaves skins/
```

## 8. Roll back

| Change | Rollback |
|---|---|
| Pause behaves badly | Set `SuspendEnabled = false` in `RoseCslolInjector`, rebuild — build runs unprotected |
| Name mod wrong | Set `NameModEnabled = false`, rebuild |
| Table removal breaks something unexpected | Restore `hashes.game.txt` from `D:\cslol\Rose\_internal\injection\tools\` and rebuild with `HashIndex` required |
| Whole feature | `git revert` the P1–P5 commits; the installer is rebuilt from the same script |

## Known residuals

- If the launcher is killed *while* holding a pause, the game stays paused until its own handle
  closes or the process ends. There is no persistent "paused" flag by design (a flag would be
  worse: it would let a crash leave the game frozen forever).
- `mod-tools` still rewrites map archives for some mods (LeeSin, Diana) at 8–16 s. The pause
  hides it and `TrimUnneededMapWads` prevents storage cost; the trigger is content-dependent and
  not externally observable (research R6).
- The loading screen **art** is still unimplemented (FR-014 / T043): the name is rewritten, the
  splash and its `_le` border are not. `_le` appears nowhere in the Python tree.
- Research R24 was written wrong the first time and corrected in `386abd2`: an entry is one `u64`
  (`hash:38 | offset:26`), and the key hash is `xxh3_64(key.lower()) & RST_MASK`. Do not "fix" the
  loader to match the old note.

