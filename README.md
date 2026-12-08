# Project Zenogias

**Zenogias is a scene interpreter for Xenogears.** It runs the original scripts from the original discs and turns them
into calls that any engine can answer. It is not a decompilation-and-recompilation, and not a port that has to be
rebuilt whenever the presentation layer changes.

The aim is a **definitive, reusable play of Xenogears**: a specification anyone can bring up against any engine, with
their own models, textures, events, scripts and translations, and get the same game underneath. The game logic is the
original game's logic; the presentation is the implementor's.

The repository holds that runtime: the interpreter, the typed campaign state, the interface the interpreter asks the
world through, one adapter that answers it for the shared WoL engine, and the checks that prove the two agree. The
scenario, the source research and the English script work live in a separate project next door, `../xeno-disc2`.

**[Project goals and the plan](docs/PROJECT_GOALS.md)** — what the interpreter is, what an implementor is expected to
bring, and what the phases ahead are.

## How it is put together

Three layers, with a clear boundary between them.

**The interpreter** owns the script and the game state: opcodes, scheduling, variables, call frames, one campaign state
and one roster. It never draws, never loads a texture and never names an engine type. Measured on this tree,
`runtime/field` (72 files), `runtime/worldmap` (47), `runtime/battling` (23) and `runtime/menu` (25) contain **zero**
references to the engine. `runtime/field/IFieldHost.cs` is the largest of the sixteen interfaces that make up the
seam, and it names no engine type at all.

**The interface** is what the interpreter asks the world to do. It is the reusable artifact: an implementor answers it
with their engine's calls.

**The adapter** is one implementation of that interface — this repository's answer, using the shared WoL engine as the
**binary SDK** published by
[RakuenSoftware/wol-engine-release](https://github.com/RakuenSoftware/wol-engine-release) and its **HD2.5D rendering
foundation**. Shared rendering belongs in that engine; Xeno owns the game rules, the scenario, the script, the scenes
and the content. See [the engine boundary](docs/ENGINE_BOUNDARY.txt) and the engine's
[repository boundaries](https://github.com/RakuenSoftware/wol-engine/blob/main/docs/repository_boundaries.md).

The SDK is vendored at `addons/wol_engine`: compiled managed and native binaries plus empty script identity stubs,
**no engine source**. `VENDOR.json` records the release and the hash of every vendored file; CI verifies it.

The runtime is **C# on Godot 4.7.2 .NET**. Python appears only **offline**, in `oracle/` and the disassembly tools at
the repository root. It never runs as part of the game.

## Building and running

The engine's qualified Godot editor is not vendored; it is extracted to `.cache/engine-editor/` (ignored). Fetch it,
compile and run:

```sh
python packaging/vendor_engine.py --commit "$(python -c 'import json; print(json.load(open("addons/wol_engine/VENDOR.json"))["commit"])')" --replace
dotnet build
.cache/engine-editor/linux-x64/Godot_v4.7.2-stable_mono_linux.x86_64 --path .
```

To move to a newer engine, publish its SDK through wol-engine-release, then run
`packaging/vendor_engine.py --commit FULL_SHA --replace` and commit `addons/wol_engine`.

## Releases

`packaging/release.py` builds the desktop player for one target on its native host:

```sh
python3 packaging/release.py linux-x64 --version v0.1.0-preview.main.1
```

It takes the engine SDK archive from [wol-engine-release](https://github.com/RakuenSoftware/wol-engine-release),
stages the project from a whitelist, exports with the qualified editor, audits the result and writes the archive and
its checksum to `dist/`. The audit refuses source, disc data and development files in the package, checks that the
pinned assemblies are the ones that shipped, and records what went in as `BUILD.json`.

The build is strict about its inputs: it runs on the target's native host, the official Godot editor and export
templates are verified against the release's SHA-512 sums, an archive whose entries would escape the destination is
refused, and the exported player is launched once with no disc installed to prove it starts. `tests/release/` holds
the preflight checks that run without exporting anything.

The three targets are `linux-x64`, `windows-x64` and `macos-universal`. The CI workflow builds each on its own host
and publishes the archives as a preview release; see `.github/workflows/desktop.yml`.

A player needs the owner's own discs. The first launch verifies and installs them locally, and the package carries
no game data.

`packaging/export_linux.sh` remains the development export, and `packaging/check_export_linux.sh --disc-root=DIR
OUTDIR` launches its result as a player would — splash, boot movie, title, New Game,
field 4 — after `packaging/export_linux.sh --validation`.
## The discs

Xeno needs the owner's own US Xenogears discs. First-run installation copies the two images off them into
`user://xenogears/` and copies **nothing else** — no assets, no text, no scripts are baked into this repository or
into a build.

At runtime the game reads those copies and runs the original scripts: a **C# interpreter per script language**
(`FieldInterpreter`, `BattleEventInterpreter`, `EnemyAiInterpreter`), the world-map program's own task owner
(`WorldMapProgram`), the Gear action programs, the original sound driver and an MDEC/XA movie decoder, all over one
campaign state. The title runs from its own field (490) with its load screen drawn by the original menu program and
Settings added; every attract movie request shares one Eldridge → Star of Tears rotation.

See [installation, runtime and validation](docs/BOOT_RUNTIME.md), [the runtime plan](docs/RUNTIME_PLAN.md) and
[content packs](docs/CONTENT_PACKS.md).

### Perfect Works Build compatibility

Patched US disc images built with [Xenogears: Perfect Works Build](https://github.com/PWBuild-Team/Perfect_Works_Build)
can be installed directly in place of unpatched images (or passed via `--disc-root=PATH`). Because Zenogias reads its
data tables, scripts, font, portraits, audio, movies and patchable program constants straight from the installed discs,
both the data-level changes and the executable/overlay options work automatically:

- **Script, font and names** — retranslated field/menu/battle text, expanded dialogue font (`0028`), portraits and
  non-ASCII/ligature kernel name glyphs (`2595`, e.g. `Weltall 2` and `El-` Gear names).
- **Gameplay & Arena** — rebalanced items, spells, monsters, Gear stats, EXP/Gold multipliers, No Deathblow levels,
  Battle Arena balance modes, 1/2 encounter rate (field and world map `0037`), and Story Mode.
- **Executable & overlay QoL options** — Fast/Instant text (`SLUS` `0x80034964`), Autorun (`0036` `0x80082c24`), Metric
  system (`2597` `0x801d7950`), No damage cap (`0038` `0x8009564c` / `0x8009d310`), and No battle flashes (`0038`
  `0x800c13c0`).
- **Audio & undubbed FMVs with softsubs** — undubbed battle voices, music placement edits, undubbed FMVs, and the
  Perfect Works Build softsub executable hook (`0x800289dc` / `0x80046208`, cue table `0x80017208`, 4bpp MDEC-strip
  subtitle files) composited onto decoded movie frames by `XenoMovieSubtitles`.

Perfect Works Build also rewrites the battle program (about 190 sites in `0038`). The battle rules read each rewritten
routine from the installed disc and run the patched version only when the disc holds it (`BattleProgramVariants`);
retail discs always run the retail rules, and words matching neither are refused. Every rewritten routine is ported:
damage, offence, defence, element, status timers and notices, the cast roll, post-hit steps, Drives, Billy's
ammunition element, Def Up, the booster, fuel, readiness and Charge, Hyper Mode, the danger critical, the Weltall
scale, the camera skip, the Defend AP bank and the gauge colours. The menu and Gear shop routines, the Battling
rebalance and the battle event dialogue are ported the same way. Field 84's stale jump into the build's shifted code
runs as on the machine (see the details).

See [Perfect Works Build details](docs/BOOT_RUNTIME.md#perfect-works-build-discs) for exact addresses and verification.

### Japanese disc support

Original Japanese PlayStation disc images (`SLPS-01160` / `SLPS-01161`) can be installed through the normal first-run
installer (both discs must come from the same region). The runtime detects the disc region from the PS-X EXE header and
maps the Japanese boot executable (`SLPS_011.60` / `SLPS_011.61`), sound driver, overlays (`0036` field, `0037` world
map, `0038` battle, `2597`/`2598`/`2599`/`2601`/`2602` menus, and Battling module 4), 1,785-glyph kana/kanji dialogue
font (`Lead = 248`), `system[27]` character-name translation, metric weights, and `BISLPS-01160` memory-card save names
through the same single-path C# runtime.

See [Japanese discs](docs/BOOT_RUNTIME.md#japanese-discs) for address mappings and verification.

## Disc 1: played through

The disc 1 route has been played from New Game to the disc change (story
progress 249, field 612) on the installed discs, **using normal pad input only**. The run ends with the native "Save?"
prompt, a disc-change save written for disc 2, and a seamless switch into disc 2's first field (670).

`tests/routes/disc1.route` is that run: 5,817 comma-separated steps of field numbers, coordinates and talk/pad/save
steps. It contains no retail text. The memory-card saves, run logs, captures and planning notes stay local and
ignored.

[docs/DISC1_ROUTE.md](docs/DISC1_ROUTE.md) has the route driver, its command line, the step syntax and the hand-off
into disc 2.

Disc 2 itself is not yet playable: the runtime can read and switch to the second disc, but the campaign beyond the
boundary is still being built. That work is scoped in `../xeno-disc2`.

## Checks

The repository is checked at three levels.

- **Offline conversion contracts** — `python -m unittest discover -s tests -p 'test_*.py'`. These read the discs when
  `XENO_TEST_DISC` points at one and skip cleanly when it does not, so CI runs them without retail content.
- **Typed domain contracts** — `dotnet run --project tests/domain/XenoDomainContracts.csproj`. Campaign, roster,
  saves and combat over typed state, with no retail content.
- **Gameplay validators** — the `tests/validate_*.py` and `tests/Validate*.cs` scenes, driven with real pad input
  against the installed discs.

CI runs all of these on the org's **self-hosted** Linux runner. A field or battle that reaches an opcode which is not
implemented yet stops with an explicit error naming the interpreter, the opcode, its operands and the script address,
then returns to the title. This is not full retail parity.

## The reconstruction material

The Disc 2 scenario, the official-source research, the English revision records and their tools live in the sibling
project `../xeno-disc2`, which is its own repository. This repository links out to it rather than owning it:

- [Playable campaign brief](../xeno-disc2/PLAYABLE_CAMPAIGN_BRIEF.txt): the continuous fifteen-chapter route.
- [Scenario](../xeno-disc2/SCENARIO.txt): preserved events, proposed gameplay and revelation gates.
- [Expansion drafts](../xeno-disc2/EXPANSION_DRAFT_01.txt): numbered scene drafts continue through the other `EXPANSION_DRAFT_*.txt` files.
- [Perfect Works audit](../xeno-disc2/PERFECT_WORKS_BOTH_DISCS.txt): omissions, supplementary history and material already present in the game.
- [Restoration register](../xeno-disc2/RESTORATION_REGISTER.json) and [source catalogue](../xeno-disc2/SOURCES.json): evidence and remaining verification.
- [English revision records](../xeno-disc2/script/ENGLISH_REVISIONS.json) and [editorial policy](../xeno-disc2/script/EDITORIAL_POLICY.txt): targeted corrections, preservation locks, optional choices and holds.
- [Chronology checks](../xeno-disc2/CHRONOLOGY_PASS_03.txt) and [character knowledge](../xeno-disc2/CHARACTER_KNOWLEDGE.txt): context that new scenes must respect.
- [Emeralda's character arc](../xeno-disc2/EMERALDA_SCENE_PASS.txt) and [antagonist scene plan](../xeno-disc2/ANTAGONIST_SCENE_PLAN.txt): source-based integration and dialogue order for the latest pass.
- [New script](../xeno-disc2/NEW_SCRIPT.txt): the Japanese-first retranslation of both discs, with its package and tools.

New staging is identified separately from released dialogue, surviving unused material, official supplementary writing
and explicit developer statements. The drafts are not presented as a recovered Takahashi screenplay.
Playable Margie is the lowest priority; the current scenes use her established NPC
role. Hammer's iconic `MAD SKILLZ` moment is preserved.

## What an implementor replaces

The retail assets are one *input* to the interpreter, not the output it is fixed to. An implementor brings their own:

| | |
| --- | --- |
| **Engine** | Any. The interpreter asks the interface; their adapter answers it. |
| **Models and textures** | Their own, in their own format, replacing retail assets wholly or in part. |
| **Events and event scripts** | New events, layered over or replacing the original ones. |
| **Translations** | Their own text, in their own script or language. |

The runtime already supports a narrow form of this: a content pack may supply replacement dialogue for
`text/field.d<disc>.<field>`, and bind movies, music, sound and pictures by logical name over the disc's own timeline.
The installer refuses any key that is not audiovisual, so a pack can never carry event data. **Widening that
vocabulary — models, textures, script blocks, event definitions — is future work**, described in
[the project goals](docs/PROJECT_GOALS.md).

## What never belongs in this repository

The discs belong to their owner. The released English and Japanese dialogue, the extracted script corpus, the converted
assets, the book scan, the third-party checkouts and the generated reports **stay on the owner's disk**. The
`.gitignore` covers the disc images, the analysis output, the reference checkouts and the build caches; the sibling
project's `.gitignore` covers the retail corpus and the source archives.

Their absence from a checkout does not mean that they were recovered cuts or that the translation is complete.

## What stays fixed

The game is the game. The central released narrative and ending are preserved; newly written material is attributed as
newly written. Preservation is about the **play**, not the assets: an implementor may replace every model and every
line of text and still be running Xenogears, because the interpreter is what makes it Xenogears.

## License

AGPL-3.0-only. See [LICENSE](LICENSE).

Zenogias is independent and unofficial, and is not affiliated with or endorsed by Square Enix.
Xenogears and its original content and branding belong to their respective rights holders. This project's code
licence grants no rights to the original game or its assets.
