# Original discs as a shared-engine testbed

Installation copies the game's data off the user's US Xenogears discs and nothing else. At runtime Xeno runs the
original Xenogears scripts and makes the calls to wol-engine. [The runtime plan](RUNTIME_PLAN.md) is binding: one C#
interpreter per script language, each opcode implemented once for every script on both discs, no per-field, battle or
actor special handling and no allowlists. Rendering, dialogue, motion, camera, sound playback and scene lifecycle have
shared engine owners; Xeno owns the interpreters, the decoders, the typed game state and the game's scenes.

## Installation

Launch `godot-dotnet --path .`. Without an installation the first-run screen (`scenes/startup.tscn`, `Startup`) asks for
the Disc 1 and Disc 2 images (BIN/CUE) and copies them on a worker thread (`XenoDiscSet.Install`,
`runtime/disc/XenoDisc.cs`): every file of each disc's file table, the movie streams as raw 2352-byte sectors and the
boot executable, each with its SHA-256, into `user://xenogears/disc1/` and `disc2/` (`disc.json` indexes them,
`XenoDiscInstall`). Nothing is converted. When both discs are copied and verified the game starts from them. The copy
lives outside the repository; `--disc-root=PATH` runs the game from another copy (the validators' option).

At start the content owner (`XenogearsAssets`) checks that both discs are installed and binds the enabled content packs.
The discs are opened once per process (`DiscFieldView.Discs`): the start reads only the two `disc.json` indexes, each
later read checks its own file's size, and the install verified every hash.

Development requirements are .NET 10 and the vendored engine SDK's qualified Godot 4.7.2 .NET editor:

```sh
python3 packaging/vendor_engine.py --commit "$(python3 -c 'import json; print(json.load(open("addons/wol_engine/VENDOR.json"))["commit"])')" --replace
dotnet build
.cache/engine-editor/linux-x64/Godot_v4.7.2-stable_mono_linux.x86_64 --path .
```

## Runtime

- **Boot and title.** Power-on runs the executable's game mode 6 (`XenoBootProgram`): the boot movie, then the field
  mode in the kernel's initial save record's field, the title field 490, whose own script runs the title. Its load
  screen (menu request 2) is drawn by the menu program's routines (`TitleMenu`, `MenuTitleScreen`); New Game returns
  result 0, Continue reads a memory-card file (`XenoMemoryCard`) into the campaign.
- **Fields.** `DiscFieldView` decodes the field archive at load (`FieldArchive`, `FieldSceneSource`, `FieldDiscDocument`)
  onto the engine's `FieldScene` and runs the field's scripts through the one field interpreter (`FieldInterpreter`,
  `FieldOpcodeTable`) every 30 Hz frame; `XenoFieldHost` makes the engine calls and `XenoFieldState` holds the scene's
  words. Menu requests (main menu, merchants, Gear merchant, party organisation, name entry, save prompt) open their
  typed screens over the one campaign (`TitleLoop.ServeDiscMenu`).
- **Battles.** Field and map encounters and scripted battles go to `TitleLoop.StartDiscBattle`; `DiscBattleView` builds
  the battle from the disc (`BattleEncounterSource`) and runs its enemy AI, event, effect and Gear action programs
  through their interpreters. The party is the live campaign's.
- **Battling.** fe bf hands the field to the Battling program (kernel module 4), read from the disc
  (`BattlingProgram`, `BattlingGearFile`, `scenes/battling`).
- **World map.** The map program has no script interpreter: `WorldMapView` loads the map decoded from the disc
  (`WorldMapScene`, `WorldMapSceneDocument`) and `WorldMapTasks` runs the mode table and task list over the typed rules
  (`WorldMapEncounters`, `WorldMapShip`, `WorldMapYggdrasil`, `WorldMapCutscene`), making the engine calls itself. Its
  random battles, menu and exits hand over to the same battle entry, main menu and field change as the fields'.
- **Movies.** Every movie plays from the disc through `XenoMoviePlayer` (MDEC and XA in C#).
- **Sound.** The original sound driver runs in the CPU/SPU sandbox at runtime (`XenoSoundDriver`, `XenoSound`,
  streamed by `XenoSoundPlayer`); fields, battles, menus and the map call the one sound service.
- **State.** One campaign (`XenoWorld`) owns the party, roster, Gears, inventory, gold, variables and flags; New Game
  reads it from the kernel's state image on the disc (`XenoNewGame`). Saves are memory-card files (`XenoMemoryCard`) in
  `user://saves/`.

## Enhanced 2D art and text

The shared graphics settings have two independent switches, each with a 2x, 4x or 8x factor: **Enhanced 2D art**
(default on, 2x) enlarges sprites, portraits and interface tiles with the engine's Scale2x-family filter, and
**Enhanced text** (default on, 4x) renders the original dialogue font at the higher resolution with anti-aliased edges.
Enlargement happens in memory when a picture is decoded; draw sizes, glyph advances and sprite anchors stay in original
pixels. Earlier `xeno/enhance_sprites` preferences migrate to `graphics/enhance_sprites`.

## Shared frame interpolation

The shared graphics dialog includes **Frame interpolation**. Source events keep their authored tick rate; rendering
samples movement, camera transforms and skeletal poses between source samples (`SceneManager` owns the sampler);
original sprite drawings remain unchanged. Display rates remain restricted to monitor-supported modes.

## Display and graphics

The shared wol-engine `DisplaySettings` autoload owns graphics preferences,
monitor detection, output synchronization and HDR. Xeno embeds the engine’s
`runtime/display/graphics_settings.tscn` directly; its title adapter owns only
game-specific menu lifecycle, audio and content packs.

Settings exposes MSAA (Off/2×/4×/8×), anisotropic filtering (Off/2×/4×/8×/16×),
world texture filtering and 50–200% 3D render scale. Presentation always uses
VSync. The frame-rate dropdown defaults to Match display and offers 30
(Original), 60, 120 and 240 FPS only when no higher than the active desktop
refresh rate. It refreshes when moving between displays; unsupported saved
choices reset to Match display. Unknown refresh capabilities offer only Match
display. There is no custom or uncapped setting and no monitor mode switching.
Field events remain at their original 30 Hz; battle events use 60 Hz.
Gear drawing samples retain their original 30 Hz durations. Rendering interpolates
FXAA is only offered when the active Godot renderer supports it. Field materials use anisotropic mipmap filters and
decoded texture pages generate mipmaps, so the setting affects actual scene textures. Menu smoothing remains independent.

The resolution dropdown contains only modes reported by the selected monitor.
Native enumeration uses Windows display settings, macOS CoreGraphics, XRandR
or Wayland output data with an identified DRM connector fallback. If mode
enumeration is unavailable, only the current verified desktop size is offered. Fullscreen uses the selected display's native resolution; the
render scale controls the 3D rendering load independently. The root canvas
adapts to the window's aspect. Movies and the original title artwork always
fit a centered 4:3 rectangle with black bars, including portrait and ultrawide
windows. These settings do not crop movies or alter the AMV event rotation.

HDR uses Godot 4.7 native display output with Forward+ (and native graphics
backend fallback). Windows selects D3D12; Linux prefers Wayland. HDR defaults to
automatic: system brightness and display calibration supply reference white and
peak luminance, with SDR fallback. The shared panel offers automatic HDR or off;
there are no nits controls. Old manual luminance preferences are discarded.

Xeno opts into the shared renderer's additive sprite and particle highlights:
bright texels in luminous battle/field effects can reach four times SDR white,
limited by current display headroom. This is newly authored presentation, not
recovered HDR information from the disc. Dim texels, opacity, ordinary artwork,
menus and original SDR FMVs retain their reference appearance; full-screen fades
are not boosted. Headroom follows monitor moves and system brightness every
rendered frame. SDR output retains the original effect values. This does not add
HDR video decoding. Physical HDR appearance still requires an HDR display with
OS HDR enabled. See the upstream engine README for usage and validation.

New Game, Continue, Sound and Settings share the left-hand title-menu arc in that
order (the owner's decision of 2026-11-12): Settings is a fourth row one arc step
below Sound, and the whole block is raised 8 lines so it stays inside the 224-line
frame (`MenuTitleScreen.Raise`, contract `MENU_DRAW_TITLE_SETTINGS`).

The launch runs the executable's first game mode, 6
(`XenoBootProgram`, 800737ec): the boot movie (disc 1 movie 18, frames 1..0xe9;
cross or start skips it), then the field mode in the save record's field, the
title field 490. New Game plays the opening movie (Eldridge, movie 15) through the
title script's own `fe 60`; circle skips it (mode bit 0x80). The title field is
drawn by the field renderer: the projection plane is the camera distance word
(800af9f8, 0x200 from the camera's initialisation) every frame, so fe 80's picture
fills the 320x224 frame; the title's actor has object flag 0x20 and is not drawn.
`tests/fieldvm/retail_field_frame.py` renders retail's frame of a field for
comparison (`--field=F --entry=E --dump=K,..`: field frames K, the calls of the
field frame 8007554c; the field mode's start runs 0x20 of them before the main
loop), and `tests/validate_field_frame.tscn` captures the port's frame of the same
field after the same number of `DiscFieldView.Tick`s; `validate_disc_title.tscn --
--boot` plays the launch from the main scene and captures each stage.

The title's attract movies rotate (the owner's decision of 2026-11-12): when the
title sits idle its script raises Eldridge (`fe 60`, file 13 + 2, pc 0104 after the
count-down 007a..0094 jumps to 00ef), and the game plays the attract showings
alternately as Eldridge and Star of Tears (disc 2 movie 8, from the disc 2 copy),
Eldridge first. New Game raises Eldridge from its own `fe 60` (pc 00c0 / 00cf) after
the load screen, whose result freezes the save record (800b02c8); a request for
Eldridge in the title field with the record not frozen is an attract showing. That
is the one rule (`TitleLoop.FieldMovieSource`, the field movie screen's source) and
its one state is `TitleLoop._titleExtraAmvNext`; New Game's Eldridge
plays as retail plays it and does not turn the rotation. The rest is retail's: the
idle count-down, `fe 61` / `fe 85` after the movie and the return to the title
script's wait. Star of Tears ends with its stream (about 2650 frames, below fe 60's
last frame 0x116e), so the title script's full-showing count (variable 0x402,
which only chooses between the two identical New Game `fe 60` sites) is not raised
for it.

Movie skips follow retail. The field movie loop (800c268c is 1 in the retail build:
the word at 80010000 is -1) reads the pad with mode bit 0x80 (80074700) and skips
on 0x20 in the repeat word 800c3900; the skip fades the CD-input volume to 0 over 10
driver ticks (80038d18(0, 10)) and the loop leaves six vertical blanks (three field
frames) later. The boot movie's cross/start skip makes the same call (80076a74 /
80076acc). The CD-input volume is the sound driver's (SpuCommonAttr at 8005a3c0,
+0x10/+0x12), ramped by its 240 Hz tick and called in the driver sandbox; the movie
player's XA output follows it. The movie decoder's own calls are modelled with it:
0 when a stream starts or stops (801d41e0, 801d4324), a ramp to 0x7fff over 0x28
ticks once a frame after the first is shown (801d3fd0) and to 0 from three frames
before the last (801d4014); game mode 6 starts at 0 (8007384c).
`validate_disc_title.tscn -- --boot --attract=3` sits idle on the title for three
attract showings and checks they alternate.



## Community content packs

See [the pack format](CONTENT_PACKS.md) for how a pack binds: an enabled pack replaces a disc movie or music piece by its
logical name when the game plays it; the disc's own data stays underneath and runs its timeline.

## Perfect Works Build discs

Patched US disc images produced by [Xenogears: Perfect Works Build](https://github.com/PWBuild-Team/Perfect_Works_Build)
(via its Windows patcher or Linux/macOS `xdelta` patches) can be installed through the normal first-run installer or
opened with `--disc-root=PATH`. Unpatched retail discs remain bit-for-bit unaffected.

Data-file modifications (retranslated field/menu/battle scripts, custom font `0028`, portraits, title screen, rebalanced
items/spells/monsters/Gears, EXP/Gold multipliers, No Deathblow levels, Battle Arena files, undubbed voices and FMVs) are
read directly from the installed disc files. In addition, the runtime reads the following patched executable and overlay
sites rather than hardcoding retail-only values:

| Option | Disc file & RAM address | Runtime behavior |
| --- | --- | --- |
| Kernel name glyphs | `2595` (dir 16 file 1) | `XenoNames.Name` / `XenoSaveRecord.EncodeName` decode and round-trip `0xc3` (space), `0x3a..0x3c` (`[`, `]`, `=`) and arbitrary single-byte glyphs via `U+E000..U+E0FF`. |
| Fast / Instant text | `SLUS` `0x80034964` (offset `0x25164`) | `FieldTextWindow.ReadSpeedOverride` detects `ori $v0, $zero, N` (`0x340200NN`, e.g. `5` or `255`) and overrides `FrameSpeed`. |
| Autorun | `0036` `0x80082c24` (offset `0x013134`) | `PortableFieldStage` detects `bne` (`0x14400007`) and inverts the field run-button check (`IFieldHost.InvertRunButton`). `XenoSound` verifies overlay length rather than a whole-file hash. |
| World-map encounters / Story Mode | `0037` `0x80075260`, `0x80075264`, `0x80075270` | `WorldMapProgram` reads `AboardPeriod`, `FootPeriod` and `EncounterCount` from the overlay's `addiu $v0, $zero, imm` instructions instead of rejecting modified hashes. |
| Metric system | `2597` `0x801d7950` (offset `0x12950`) | `MenuProgram.MetricWeights` / `MenuProgram.IsMetric` detects the NOP'd kg→lbs conversion and displays raw kilograms in `CharacterEquipmentCatalog.Weight`. |
| No damage cap (>9999) | `0038` `0x8009564c`, `0x8009d310` | `BattleOverlayTables` reads foot and Gear damage caps (`0` = uncapped) into `BattleState.FootDamageCap` / `GearDamageCap`. |
| No battle flashes | `0038` `0x800c13c0` (offset `0x518d0`) | `BattleOverlayTables.BattleFlashesDisabled` skips additive screen flashes (`mode` 1 and 3) in `PortableBattleStage.OnBattleFade`. |
| FMV softsubs | `SLUS` `0x800289dc`, `0x80046208`, `0x80010a74`, `0x80017208` | `XenoMovieSubtitles` loads the 4bpp MDEC-strip subtitle file from the disc and alpha-blends active cues onto RGB24 frames in `PortableMoviePlayer`. `XenoSoundDriver` accepts the 4-byte hook at `0x80046208` while still verifying the sound driver hash. |

The menu reads its tables as data: item, ether, accessory and equipment rows, the deathblow requirement copies (menu
member 43 and the Result program's `18/0`), appended Gear part rows and repeated merchant stock rows are taken as the
disc holds them. `dotnet run --project tests/domain/XenoDomainContracts.csproj -c Release -- --pw-discs=<installed root>`
builds every catalogue the game needs before its first frame from an installed (patched) disc pair.

Battles on Perfect Works Build discs are supported. Its `0038` rewrites about 190 sites of the battle program.
`BattleProgramVariants.Read` identifies each ported site by the SHA-256 of its words and the caves it jumps to (option
words such as the damage caps zeroed), selects the retail, bug-fix or rebalanced routine, and refuses any other words.
`XenoDomainContracts --pw-discs=<install>` prints the routines each installed disc holds.

| Site | Rebalanced routine |
| --- | --- |
| `8009c3f8` | Gear record status rider (flag `4000h`) tested before the weapon's |
| `8009d978` | Gear Ether amplifier halved under ETH Down, at least 4 |
| `8009cbc4..8009d354` | Gear damage: `+80h` power bits, offence*4 - offence/8 + power - defence*3, failed cast doubled |
| `8009dae0` | Gear Ether defence boost bit `80h` |
| `80094eec..80095690` | On-foot damage: defence tenth bits, pierce (flag 8), offence*4 - offence/4 + power - defence*3 |
| `80097348` + `8009b3c0` | Power mode 2 twentieth |
| `80097660` + `80083154`, `80095c2c` | Defence byte factor, Gear armour halving; the bug-fix patch's Def Up (`80097718`) |
| `800965ec` + `80095cdc` | Element defence factor |
| `8009962c` | Status timer slots |
| `80096888` | Ether cast roll inverted |
| `8009452c`, `800958d8..80095c2c`, `80095cb4`, `800c3494` | On-foot post-hit steps (flags `4000h`, 4, `80h`; kind 2 duration `+12h`) |
| `8009b46c..8009b680` | Danger critical (Chu-Chu loadout 7): 25% chance, Bart Jr Doll 100% |
| `8009b684..8009bac4` + `80070478` | Condition notices (group 0 mask `40h`, group 2 mask `800h`) |
| `8009c610` | Hyper gauge gains twice the record |
| `80098a88` | Battle-start Gear records: Weltall's (Gears 0 and 1) `+74h` is 16, not 10 |
| `8007a854` | Enemy AI opcode 01 sets the camera skip (`800c2048`) from operand 4 |
| `800acbd0`, `800adbf4` | Gear VM: `3f` clears the camera skip, `68` skips the camera when set |
| `80081538` + `8009b3ac` | Defend banks AP on foot (bug-fix and rebalanced) |
| `80075e4c` + `8009cc08` | Gauge colour reads the Gear's `+82h` |
| `800830fc`, `8009a5f4`, `8009aeb4` + `8009cbc4`, `80071770` | Booster in Gear `+82h` bit `8000h`: command, lamp, fuel (generators, tank/50), readiness |
| `8009a384` | Charge fuel factor 10 |
| `80094390` + `8009b368` | Billy's records 4/5 take the equipped ammunition's element (bug-fix and rebalanced) |
| `80097f5c..80098044` | Drives (record `+20h..+24h`) added to attack, defence, ether, ether defence, agility |
| `8009abb0`, `8009ace8` | Def Up descriptors: command loadout 3's records 25, 26, 28..31 |

Where the patch reads machine state the runtime has no model of, the rules follow the patch's stated intent and say so
in place: the on-foot Combo test reads a stale stack byte (`801ffc8d`), so the battle's Combo flag stands in for it.

The rebalanced Drives setup reaches the agility cap with a clobbered register (it reads low RAM); the cap is kept.

The words of `0038` that no site hashes need no port: `8009b240..8009b368` is a compacted copy of the retail table
setup with the same stores, `8009b3dc..8009b460` is padding and an unreferenced `j 8003800c`, the flash word
`800c13c0` and the command-ring layouts `800c2460` / `800c2e8c` are read as data, and `800c34dc` is a relocated jump
table entry. The patched attack records are data too; the one ether status record only these discs hold (Chu-Chu's
record 23, status group `c0h`) runs as the program does, with no condition applied. Gear bank 20 holds no Gear's
records (Gear records are 0..19).

The other programs the build rewrites are detected the same way, per site, by `*Variants.Read`:

| Program | Detector | Rewritten routines |
| --- | --- | --- |
| Menu `16/3`, Gear shop `16/8` | `MenuProgramVariants` | Drive caps per step, agility up to 20, Gear part defence halfwords, pilot ability parts (effects 6..8), the shop keeping the Ether amplifier |
| Name entry `16/6` | `MenuProgram` trailing | strips a trailing space (retail strips `s`) |
| Battling `1/11` | `BattlingProgram.Rebalanced` (65 ranges, one hash) | Gear HP and rule bytes `+1bh..+1fh`, speed factor, boost heat, stagger load and knock-down threshold, the melee mark, surface cooling, the projectile and volume hit rules, the computer's recovery, gauge and idle timers, the menu's Gear cycling |
| Battle event overlay `32/-1` | `EventOverlayVariants` | dialogue width in text columns and the script's line count (`801e6ce8`) |
| Boot executable | `ExecutableVariants` | the face-button swap at `80018d00` is detected; Xeno's pad word comes from named actions, so it is not applied |

The Battling oracles (`tests/validate_battling_{match,fighter,opponent}.py`) run the disc's own program in Unicorn and
replay through `runtime/battling` on either build. Battle event opcode `19h` (dialogue with the portrait in the
operand), reached first by the build's event 27, is implemented for every program.

The build's data needed three decoder changes: world maps 1, 4, 5 and 6 pad their metadata with up to 11 zero bytes;
Gear stock is checked against the disc's own part tables (one more Gear weapon row); and three Gear event records
(Gear 20 slot 21, Gear 18 slot 20, Gear 30 slot 21) name joints the machine reads past the file or past the skeleton,
memory Xeno does not model: with no stated intent, they resolve to the bone's or the root's origin.

`--pw-discs=<install or disc image>` decodes every field's dialogue, the menu VRAM, the battle overlay tables, all world-map
packages, every Battling Gear, the result data, the HUD's technique lines and every battle sound bank, and prints each
detector. It passes on the option builds (100% and 50% EXP, normal, fast and no-GFX text), the bug-fix build and both
Story Mode builds. Story Mode's world map has an encounter count of 0: no timers, so no world-map battles.

The build's own scripts hold stale jumps. In field 84 (the Gear dock of Bart's desert hideout) the build moves code
8 bytes down but actor 2 still jumps to the old `1a1h`, now inside an instruction. There the machine runs `e0` on actor
16 and a compare, reading variables `fdcah`, `c001h` and `f600h`, past the 2 KiB bank. Those reads land in the field
heap's first party sprite buffer, which holds the member's unpacked drawing (`FieldPartyBufferAlias`: the bank at
`800c3a68`, then from `800c4278` the common sound bank and three `14000h` party buffers). Xeno reads them from the same
drawing, as the machine does, so the field runs on: the original program run in Unicorn reads 0, `1108h` and 8, and
Xeno reads the same. The same stale jumps in fields 75, 162, 618 and 713 land on instructions Xeno runs as the machine
does.

## Japanese discs

Original Japanese PlayStation disc images (`SLPS-01160` Disc 1 and `SLPS-01161` Disc 2) are supported alongside US
discs through the same installer and C# runtime (`XenoDiscRegion.Japan`, detected from the PS-X EXE header at offset
`0x4c`):

- **Install & saves:** `XenoDiscImage.Executable` accepts `BOOT = cdrom:SLPS_011.60;1` (without a leading backslash),
  `XenoDiscSet.Install` rejects mixed-region disc pairs, and `XenoMemoryCard.FileName` supports `BISLPS-01160`.
- **Fonts, kanji & names:** `XenoFont` / `XenoText` / `FieldTextWindow` / `BattleInterfaceSource` use the disc font's
  `Lead` (`248`, `0xf8..0xfe` wide kanji pages, 1,785 glyphs), preserve `0x00` second bytes in two-byte kanji strings,
  and translate kernel name slots through `system[27]` (`XenoNameCodes.EncodeDialogueName`).
- **Executable & overlays:** `XenoExecutable` maps `SLPS_011.60` / `SLPS_011.61` addresses (`-0x158` sound driver &
  module table, `-0x95c`/`-0x960` static data, `-0x174` target marker); `XenoSoundDriver` verifies the Japanese driver
  hash and calls the `-0x158` entry points (`CdVolumeLeft = 0x80059a6c`); overlays map their JP data tables (`0036`
  `-0x1b8`, `0037` `-0x2a8`, `0038` `+0xf0`/`+0xa8` with `JapanBase = 0x8006f180`, menu `2597`/`2599` `-0x1b8`, `2598`
  `-0x14`, `2601` `+0xb4`, `2602` `+0x3c`, Battling `-0x54`). Japanese discs natively use metric weights.

## Verification

Logic checks run headlessly; rendered checks use an isolated virtual display, never the desktop. The disc checks take the
copy install with `--disc-root=PATH` (or `--discs=PATH` for the domain contracts) and never touch the player's files.

```sh
dotnet build --no-restore
dotnet build tests/domain/XenoDomainContracts.csproj && dotnet run --no-build --project tests/domain/XenoDomainContracts.csproj
dotnet run --no-build --project tests/domain/XenoDomainContracts.csproj -- '--pw-check=disc1.bin|/path/to/Perfect_Works_Build'
dotnet run --no-build --project tests/domain/XenoDomainContracts.csproj -- '--jp-check=disc1_jp.bin|disc2_jp.bin'
dotnet run --no-build --project tests/domain/XenoDomainContracts.csproj -- --discs=INSTALL --disc-battle-drawn=15.0
dotnet build tests/fieldvm/FieldVmTests.csproj && dotnet run --no-build --project tests/fieldvm/FieldVmTests.csproj -- unit
godot-dotnet --path . res://tests/validate_disc_title.tscn -- --boot --disc-root=INSTALL --save-root=DIR
godot-dotnet --path . res://tests/validate_disc_worldmap.tscn -- --disc-root=INSTALL --field=1 --map ...
godot-dotnet --path . res://tests/validate_packs.tscn -- --media=DIR --root=DIR
```

The validators play like a player with real pad input from New Game's campaign (or a campaign earned by play): the
title and launch (`validate_disc_title`), the opening route (`validate_disc_opening`), field walkers, pictures, menus
and movies (`validate_disc_walkers`, `validate_disc_pictures`, `validate_disc_menus`, `validate_disc_movie`), battles
and encounters (`validate_disc_battle`, `validate_disc_encounter`), Battling (`validate_disc_battling`), the world map
(`validate_disc_worldmap`) and the install itself (`validate_disc_install`). The retail oracles are Python over an
offline MIPS sandbox (Unicorn) of the original executable and overlays: they read the disc through `oracle/`
(`oracle/xenogears_disc.py`) and write cases the C# contracts compare against (`tests/fieldvm`, `tests/battlevm`,
`tests/battlefx`, `tests/gearvm`, `tests/battleui`, `tests/validate_*.py`).

## Provenance

| Content | Owned US source |
| --- | --- |
| Boot movie | Disc 1 directory 0x19 file 18 |
| Eldridge | Disc 1 directory 0x19 file 15 |
| Star of Tears | Disc 2 directory 0x19 file 8 |
| Title | Field 490's own script and pictures |
| Load screen | The menu program and its bundle (module 7, file 2599) |

Loader and script semantics use [Noah](https://github.com/yaz0r/Noah), checked locally at
`d725fe231e56a895c17df0554042b9e2bd1acb78`. Its MIT notice is retained in `third_party/noah/LICENSE`. Noah is a source
reference, not a runtime dependency.

## Documented assumptions

- Battle effect task locals read before the task writes them (indexed a0/a5/ae/b6/b7/c5 on an unwritten local) read as
  0. Retail allocates task objects from the heap (800233a4 -> 80031bdc) and neither 80023804 nor 80023b84 clears the
  locals +8e..+9d, so the original value is whatever the previous heap occupant left and is not determined by the disc.
  The only known case is the guest Gear death drawing of battle 79:0 (resident bank 0x77d), where the byte is the dying
  Gear's drift speed. Decided by the project owner on 2026-11-11 in place of an emulator measurement.
- A Gear effect record placed on its recipient (placement bit 80h) whose bone lies past the recipient's node table is
  placed at the owner's (attacker's) same node, moved to the recipient. Retail 800ae3b0..800ae448 takes the node of the
  recipient's model (800d3368[first target], +4) at model +2c + bone * 7ch with no bound against its node count, so
  it reads memory after the table, which the disc does not determine. The known case is battle 79:0, enemy Gear
  action 33 (bank 199 pose 65 record 4, bone 66) against Weltall (51 nodes) and the guest Gears (43); the attacker has
  78. A bone inside the recipient's table keeps the recipient's node. Decided by the project owner on 2026-11-11.
- The Gear cockpit decoration (retail 80088b80, `runtime/combat/GearCockpitDecoration.cs`, drawn by
  `BattleInterface.DrawFuelLine`) runs on its own random generator instead of the battle's. Retail calls it every
  frame from the per-frame HUD (80076418 / 800764ec) while work2 (800d2d28) +adh is set, i.e. while a mounted player
  sits in the command menu, and its rolls go through 8001bd40 -> 8003fa38, the kernel generator on seed 8005a1fc that
  the battle rules also use (`XenoWorld.RandomSeed`): one roll per idle frame, two or three when a glide starts and
  twenty per gliding frame. Retail battle results therefore depend on how long the player stays in the menu. The port
  draws the decoration identically (same generator, same rolls, same glyphs) but on a separate seed owned by the
  decoration, which never reads or advances `XenoWorld.RandomSeed`. That seed starts each battle at 0
  (`GearCockpitDecoration.InitialSeed`, the value 8005a1fc holds at power-on: it lies in the boot executable's bss),
  when the battle's decoration is created along with the overlay's glide statics (800c207c idle = 1); it is not taken
  from the battle seed, so opening the panel never touches the battle generator. Proven by
  `tests/validate_gear_command_panel.py` (retail 80088b80 against the decoration started on the same seed, seed 0
  among the runs) and the domain contract `--gear-decoration-isolation=<save>|<battle.combat.json>|<runs>|<wait>`
  (presenting the decoration leaves the battle seed unchanged on every frame, and battles with and without it, and
  with extra menu time, end identically). Decided by the project owner on 2026-11-11.
