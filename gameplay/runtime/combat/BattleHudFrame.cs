// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>One party slot as the battle HUD reads it (the live combatant: party record, entity record, AP stock and the
/// slot's HUD state byte).</summary>
/// <param name="Selector">The AP-or-fuel selector work+853dh+slot*1e4h: 1 the AP stock, 2 the fuel.</param>
/// <param name="State">The slot's HUD state work2+90h+slot: 0 idle (waiting for its turn), otherwise its turn (8008023c sets 3;
/// the bar's move to the command area counts down to 1).</param>
/// <param name="Commanding">The command phase of the slot's turn is open (work2+cbh): its command-area gauge is drawn.</param>
public readonly record struct BattleHudMember(bool Filled, int Character, bool Mounted, int Selector, long Hp, long MaxHp, long ApStock, long Fuel, long MaxFuel,
    int Readiness, int SavedReadiness, int Status7c = 0, int Status84 = 0, int Status86 = 0, int State = 0, bool Commanding = false, int GearStatus82 = 0);

/// <summary>
/// What the combat interface puts into VRAM and the tables the HUD positions from, loaded at battle start as the combat
/// interface program does (directory 12 file 2 at 801e4000, its loader 801e5674..801e56f8): the glyph table (directory 12
/// file 1 part 0, pointer 800d2f5c), the sprite uploads (part 1 through 8002dde4), each party slot's portrait (part 35,
/// eleven 24 x 24 8-bit TIMs of 460h bytes, through 80078310(portraits, 61h)); the party window columns 800c3068 and slot
/// offsets 800c3254 of the battle overlay.
/// </summary>
public sealed class BattleHudSource
{
    public const int PortraitGlyph = 0x61, GaugeGlyph = 0x5c, PortraitBytes = 0x460;
    public GlyphTable Glyphs { get; }
    public PsxVram Vram { get; }
    public int[] Columns { get; }
    public int[] Offsets { get; }
    public CommandRingTables Ring { get; }
    public DeathblowDisplayTables Deathblows { get; }
    /// <summary>The dialogue font (directory 1 file 4) the labels are rendered with (80034eac).</summary>
    public XenoFont Font { get; }
    /// <summary>The system texts (directory 1 file 5, [80059360]): bank c is character c's Deathblow names (80033784).</summary>
    public byte[][] System { get; }
    public XenoDisc Disc { get; }
    /// <summary>The battle messages ([800d39f0] = part 37 of the interface container, unpacked by 801e572c), entries by
    /// 80033728.</summary>
    public byte[] Messages { get; }

    private BattleHudSource(XenoDisc disc, GlyphTable glyphs, PsxVram vram, int[] columns, int[] offsets, CommandRingTables ring, DeathblowDisplayTables deathblows, XenoFont font, byte[][] system, byte[] messages)
    { Messages = messages; Disc = disc; Glyphs = glyphs; Vram = vram; Columns = columns; Offsets = offsets; Ring = ring; Deathblows = deathblows; Font = font; System = system; }

    /// <summary>80033784(character, row): the character's Deathblow name, system text bank [character] entry row.</summary>
    public byte[]? DeathblowName(int character, int row) => (uint)character < (uint)System.Length ? BattleInterfaceSource.Entry(System[character], row, Font.Lead) : null;

    /// <summary>The labels and their windows over this VRAM (8007819c's set-up).</summary>
    public BattleHudLabels Labels() => new(Vram, Font, new BattleWindowFrame(Glyphs), Disc);
    /// <summary>The Deathblow input display over this VRAM.</summary>
    public BattleDeathblowDisplay DeathblowDisplay() => new(Glyphs, Vram, Deathblows, Font, DeathblowName, Disc);

    /// <param name="vram">The battle's one VRAM, which the interface's uploads go into.</param>
    /// <param name="party">The character of each party slot (800d2d24), -1 for an empty slot.</param>
    public static BattleHudSource Load(XenoDisc disc, PsxVram vram, ReadOnlySpan<int> party)
    {
        var banks = ResourceContainer.Split(disc.DirectoryFile(BattleInterfaceSource.CombatDirectory, BattleInterfaceSource.CombatFile), maxCount: 1024);
        var glyphs = new GlyphTable(XenoDisc.Unpack(banks[0]));
        ModelTextures.Upload(vram, XenoDisc.Unpack(banks[1]), relocate: false);
        // 801e56c4: 80033698(0, 1f0h), the executable's 32 text colours (80050190) at (0, 1f0h).
        UploadTextPalette(disc, vram);
        UploadPortraits(vram, glyphs, XenoDisc.Unpack(banks[35]), party);
        var overlay = new BattleOverlayTables(disc);
        var columns = new int[BattlePartyWindow.Columns]; var offsets = new int[BattlePartyWindow.LayoutOffsets];
        for (int index = 0; index < columns.Length; index++) columns[index] = overlay.Half(0x800c3068 + (uint)index * 2);
        for (int index = 0; index < offsets.Length; index++) offsets[index] = overlay.Half(0x800c3254 + (uint)index * 2);
        var system = ResourceContainer.Split(XenoDisc.Unpack(disc.DirectoryFile(BattleInterfaceSource.SystemDirectory, BattleInterfaceSource.SystemFile)), maxCount: 1024);
        return new(disc, glyphs, vram, columns, offsets, CommandRingTables.Read(overlay), DeathblowDisplayTables.Read(overlay), XenoFont.Load(disc), system, XenoDisc.Unpack(banks[37]));
    }

    /// <summary>80033698(0, 1f0h): LoadImage of the 32 halfwords at 80050190 (the CLUTs 800595d4 = GetClut(0, 1f0h) and 80059414 =
    /// GetClut(10h, 1f0h)).</summary>
    public static void UploadTextPalette(XenoDisc disc, PsxVram vram)
    {
        var executable = disc.Executable();
        int offset = XenoExecutable.FileOffset(executable, 0x80050190u);
        var palette = new ushort[32];
        for (int i = 0; i < 32; i++) palette[i] = global::System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(executable.AsSpan(offset + 2 * i));
        vram.Write(0, 0x1f0, 32, 1, palette);
    }

    /// <summary>80078310(portraits, 61h): for each filled slot, the character's TIM (portraits + character * 460h) with its
    /// CLUT at glyph 61h + slot's CLUT origin and its pixels at that glyph's texel origin (80026338) moved right by six
    /// words a slot. (The overlay's alternative for 800d3294 set, character 0bh in slots 1 and 2, is not modelled: no battle
    /// of this port sets 800d3294.)</summary>
    public static void UploadPortraits(PsxVram vram, GlyphTable glyphs, byte[] portraits, ReadOnlySpan<int> party)
    {
        for (int slot = 0; slot < Math.Min(3, party.Length); slot++)
        {
            int character = party[slot]; if (character < 0) continue;
            if ((character + 1) * PortraitBytes > portraits.Length) throw new InvalidDataException($"No battle portrait for character {character}.");
            var tim = PsxTim.Read(portraits, character * PortraitBytes);
            var source = glyphs.Source(PortraitGlyph + slot);
            vram.Upload(tim, pixelsAt: (source.X + 6 * slot, source.Y), clutAt: (source.ClutX, source.ClutY));
        }
    }
}

/// <summary>
/// The battle HUD drawn as the battle overlay draws it every frame (80076548 by the HUD mode 800c3e4c: 1 80076418, 2
/// 800764ec, 0 800764b4; nothing while 800c492a is set), into the order-table entry the HUD links at ([800ccb04] + 4), as
/// GPU packets (<see cref="MenuPacket"/>) drawn by the one packet presenter. The primitives are the ones the combat
/// interface builds at battle start and the per-frame builders refresh:
/// <list type="bullet">
/// <item>801e5924: the gauge primitives (POLY_GT4, texels from glyph 5ch's first quad through 80026338, colours 80h above and
/// 0 below, CLUT rows (5ch's CLUT y) - 1 normal, - 3 status 1000h, - 2 status 8000h, + 0 the command gauge) and the AP /
/// fuel bars (POLY_G4, bottom colour 4fh grey).</item>
/// <item>801e5ee8, per filled slot at x = 800c3254[layout * 3 + slot] + 60h * slot: the bar frame (glyph 52h half size at
/// (x + 44h, 24h), then 53h half size there in shadow, 80076c34), the portrait (glyph 61h + slot at (x + 1ch, 14h)) and the
/// Ap / fuel labels (90h at (x + 38h, 27h), 91h at (x + 3ch, 27h)).</item>
/// <item>80077990: the draw modes 8908h (texture page of glyph 5ch, window from (2 * (x &amp; 3fh), y, 100h, 100h)) and 8920h
/// (window 0, 0, 100h, 100h).</item>
/// <item>Per frame: 800742a0 (<see cref="BattlePartyWindow.AppendRows"/>: AP or fuel digits, HP digits with the 80072938
/// shade), 80075938 / 80075168 (<see cref="BattlePartyWindow.Gauge"/> / <see cref="BattlePartyWindow.Bar"/>), 80073538
/// (<see cref="BattlePartyWindow.AppendTimeLabel"/>; it marks the slot's AP parts drawable, work2+cch+slot).</item>
/// </list>
/// Linked by 80073b64 (each slot's Time label; for each drawable slot the Ap or fuel label and the AP / fuel digits; the HP
/// digits; per filled slot the portrait, then for a drawable slot the bar frame and the bar) and 80073fb8 (draw mode 8920h,
/// the gauges of slots whose gauge is shown while the mode is 1, draw mode 8908h). AddPrim links at the head of the entry,
/// so the GPU draws them last-linked first.
/// </summary>
public sealed class BattleHudFrame
{
    public const int HudEntry = 1;
    private const int Normal = 0x80, Grey = 0x4f, Shadow = 0x40;
    private readonly BattleHudSource _source;
    private readonly int _gaugeDepth, _gaugeX, _gaugeY, _gaugeClutX, _gaugeClutY;
    private readonly PartyWindowGlyph[] _rows = new PartyWindowGlyph[BattlePartyWindow.RowGlyphs];
    private readonly PartyWindowSprite[] _labels = new PartyWindowSprite[BattlePartyWindow.TimeLabelGlyphs];
    private readonly List<MenuPacket> _scratch = new(16);
    public MenuOrderTable Table { get; } = new();
    public PsxVram Vram => _source.Vram;
    private readonly BattleCommandRing _ring;
    /// <summary>The Gear cockpit (80088b80, 80074ab8), linked after the draw modes in HUD modes 1 and 2.</summary>
    public BattleCockpitFrame Cockpit { get; }
    /// <summary>The Item list (<see cref="BattleHudLists"/>): its pools by 80073f08 (modes 1 and 2), its primitives by 800745ec
    /// (mode 1), its windows in 80073fb8's loop.</summary>
    public BattleHudLists Lists { get; }
    /// <summary>The target arrows (<see cref="BattleHudArrows"/>), 80074d4c in HUD mode 1 after the lists.</summary>
    public BattleHudArrows Arrows { get; } = new();
    /// <summary>800ccb34: the frame's buffer index, flipped after each frame as the battle loop does.</summary>
    public int Buffer { get; private set; }

    /// <summary>The gauge CLUT rows 80077990 saves (StoreImage at work+8970h / 8fa0h / 95d0h / 9c00h, four copies each):
    /// rows (glyph 5ch's CLUT y) - 1, + 0, - 2, - 3, words 1..198.</summary>
    private readonly ushort[][] _gaugeRows = new ushort[4][];
    private static readonly int[] GaugeRowOffsets = [-1, 0, -2, -3];
    private const int GaugeRowWords = 0xc6;
    private int _ticks, _cycle;

    // The bar's move into the command area (work2: +90h + slot the state, +34h / +44h the start, +54h / +5ch the step,
    // +64h / +6ch the travelled distance in 1/256, +104h / +106h scale and angle, +a9h / +abh the steps and turns due).
    private readonly int[] _moveState = new int[3];
    private int _moveStartX, _moveStartY, _moveStepX, _moveTravelX, _moveTravelY, _moveX, _moveY, _moveScaleDrawn, _moveAngleDrawn;
    private ushort _moveScale, _moveAngle;
    private byte _moveSteps, _moveTurns;
    private bool _moving;

    /// <summary>800765c4(slot): the start at the slot's bar (x = 800c3254[layout * 3 + slot] + 60h * slot + 48h, y 1ch; a
    /// mounted slot other than character 7: + 44h, 24h), the goal (10h, 98h), the x step ((x - 5 - 10h) &lt;&lt; 8) / (98h - (y +
    /// 5)) per 1/256 of y, scale 800h, angle 0, six steps and one turn due; state 2.</summary>
    private void StartMove(int slot, int layout, in BattleHudMember member)
    {
        int column = _source.Offsets[layout * 3 + slot] + 0x60 * slot;
        bool cockpit = member.Mounted && member.Character != 7;
        _moveStartX = column + (cockpit ? 0x44 : 0x48); _moveStartY = cockpit ? 0x24 : 0x1c;
        uint height = (uint)(0x98 - (_moveStartY + 5));
        _moveStepX = (int)(((uint)(_moveStartX - 5 - 0x10) << 8) / height);
        _moveScale = 0x800; _moveSteps = 6; _moveTravelX = _moveTravelY = 0; _moveAngle = 0; _moveTurns = 1;
        _moveState[slot] = 2;
    }

    /// <summary>80076710(slot): the steps due (x travel -= step, y travel += 100h; place = start + travel / 256 as the
    /// unsigned shift leaves its low halfword), drawn at the last; then each turn due adds 66h to the scale and 80h to the
    /// angle; the bar has arrived (state 1) once x is at most 10h or y at least 98h.</summary>
    private void StepMove(int slot)
    {
        if (_moveSteps == 0) throw new InvalidOperationException("The bar's move has no step due (80076710 would draw from an unset place).");
        for (int i = 0; i < _moveSteps; i++)
        {
            _moveTravelX -= _moveStepX; _moveTravelY += 0x100;
            _moveX = (short)(((uint)_moveTravelX >> 8) + (uint)_moveStartX); _moveY = (short)(((uint)_moveTravelY >> 8) + (uint)_moveStartY);
        }
        _moveSteps = 0; _moveScaleDrawn = _moveScale; _moveAngleDrawn = _moveAngle;
        for (int i = 0; i < _moveTurns; i++) { _moveScale += 0x66; _moveAngle += 0x80; }
        _moveTurns = 0;
        if ((ushort)_moveX <= 0x10 || (ushort)_moveY >= 0x98) _moveState[slot] = 1;
    }
    /// <summary>work2+cch+slot: the slot's AP / fuel parts are drawable (set by 80073538 on an idle frame, kept through an
    /// on-foot turn).</summary>
    private readonly bool[] _drawable = new bool[3];

    /// <param name="decorationSeed">The cockpit decoration's own generator seed (<see cref="GearCockpitDecoration"/>).</param>
    public BattleHudFrame(BattleHudSource source, uint decorationSeed = GearCockpitDecoration.InitialSeed)
    {
        _source = source; _ring = new BattleCommandRing(source.Glyphs, source.Ring); Cockpit = new BattleCockpitFrame(source.Glyphs, decorationSeed);
        Lists = new BattleHudLists(source, () => Buffer);
        var gauge = source.Glyphs.Source(BattleHudSource.GaugeGlyph);
        _gaugeDepth = gauge.Depth; _gaugeX = gauge.X; _gaugeY = gauge.Y; _gaugeClutX = gauge.ClutX; _gaugeClutY = gauge.ClutY;
        for (int row = 0; row < 4; row++) _gaugeRows[row] = source.Vram.Read(1, _gaugeClutY + GaugeRowOffsets[row], GaugeRowWords, 1);
    }

    /// <summary>8008a144, run by the frame tick of HUD modes 1 and 2 (8008a274 / 8008a3ec; twice a battle frame): every
    /// second call the four gauge CLUT rows are loaded again from their saved copies starting 2 * work2+30h words in
    /// (LoadImage of the rectangles at work+8950h..8968h), the start then advancing by 4 and wrapping to 0 from c7h: the
    /// gauges' colours run. True when the rows were written.</summary>
    public bool Tick()
    {
        // 8008a274: the bar move's step counts (work2 + a9h += 6, + abh += 1).
        _moveSteps = (byte)(_moveSteps + 6); _moveTurns = (byte)(_moveTurns + 1);
        if ((++_ticks & 1) == 0) return false;
        var window = new ushort[GaugeRowWords];
        for (int row = 0; row < 4; row++)
        {
            for (int i = 0; i < GaugeRowWords; i++) window[i] = _gaugeRows[row][(2 * _cycle + i) % GaugeRowWords];
            _source.Vram.Write(1, _gaugeClutY + GaugeRowOffsets[row], GaugeRowWords, 1, window);
        }
        _cycle += 4; if (_cycle >= 0xc7) _cycle = 0;
        return true;
    }

    private BattleCommandArea? _command;

    /// <summary>The name labels and their windows (<see cref="BattleHudLabels"/>): 8007500c in HUD modes 1 and 2, the windows in
    /// 80073fb8's loop.</summary>
    public BattleHudLabels? Labels { get; set; }
    /// <summary>The on-foot Deathblow input display (<see cref="BattleDeathblowDisplay"/>), 80074eec in HUD mode 1.</summary>
    public BattleDeathblowDisplay? Deathblow { get; set; }

    /// <summary>One step of the player's turn loop 80080160 before the frame's draw: the command area of the slot whose
    /// command phase is open builds or fades its ring (<see cref="BattleCommandRing"/>); null when no command phase is open
    /// (work2 + cbh cleared by 80080970; the next turn starts with no page built, +2e2h = ffh).</summary>
    public void Command(BattleCommandArea? area)
    {
        _command = area;
        // The ring is linked while work2 + cbh is set; a list (8008bed8) clears it while it is open, the AP dividers (work2 +
        // 97h) stay.
        if (area is { Ring: true } open) _ring.Advance(open); else _ring.Reset();
    }

    /// <summary>One frame of the HUD for the three party slots. <paramref name="mode"/>: 800c3e4c; <paramref name="hidden"/>:
    /// 800c492a.</summary>
    public MenuOrderTable Draw(ReadOnlySpan<BattleHudMember> party, int mode, bool hidden)
    {
        try { return Link(party, mode, hidden); }
        finally { Buffer ^= 1; }
    }

    private MenuOrderTable Link(ReadOnlySpan<BattleHudMember> party, int mode, bool hidden)
    {
        Table.Clear(); _moving = false;
        int commanding = -1;
        for (int slot = 0; slot < Math.Min(3, party.Length); slot++) if (party[slot].Filled && party[slot].Commanding) commanding = slot;
        var command = commanding >= 0 ? _command : null;
        if (party.Length != 3) throw new ArgumentException("The battle HUD draws three party slots.");
        if (hidden) return Table;
        // 800764b4 (mode 0): the windows' growth (8008fad8), the event program's own pictures and 80073fb8's draw modes and windows.
        if (mode == 0) { DrawModes(party, mode); return Table; }
        int filled = 0; foreach (var member in party) if (member.Filled) filled++;
        if (filled == 0) return Table;
        int layout = filled - 1;
        var drawable = _drawable;
        // 800764ec (mode 2, while a battle event runs) runs 80073538 but links none of the party window: only 80073fb8's
        // draw modes.
        bool linked = mode == 1;
        // 80073b64's first loop: the AP dividers of an on-foot command phase (work2 + 97h, cleared after 80080160 returns).
        // While a list is open (the ring's work2 + cbh cleared) the dividers stay: the slot is the one taking its turn.
        int turnSlot = -1;
        for (int slot = 0; slot < 3; slot++) if (party[slot].Filled && party[slot].State != 0) turnSlot = slot;
        if (linked && turnSlot >= 0 && _command is { } area && !party[turnSlot].Mounted) _ring.LinkDividers(Table, HudEntry, area.Ap, area.TurnAp);
        // 80073b64: the Time labels (pool 2e08h + 320h * slot) of the idle slots (80073538 state 0); a slot taking its turn
        // (state 1, once 800765c4 / 80076710 have moved the bar to the command area) has its bar frame there instead:
        // 80025fa8 with glyph 52h, then 53h in shadow, at (10h, 98h), scale 1000h, angle c00h (80073838) into the fourth pool
        // (work+3768h); its AP parts are not drawable (800739b4 clears work2+cch+slot). Before, the bar moves there (states 3
        // and 2: 800765c4, 80076710).
        for (int slot = 0; slot < 3; slot++)
        {
            var member = party[slot]; if (!member.Filled) { drawable[slot] = false; continue; }
            // 80073988: a slot past its bar's move keeps its AP parts drawable on foot, a mounted one (not character 7) not.
            if (member.State != 0)
            {
                if (member.Mounted && member.Character != 7) drawable[slot] = false;
                // work2 + 90h + slot: 8008023c sets 3 as the turn begins; 800765c4 sets the move up (state 2), 80076710 steps it
                // until the bar reaches the command area (state 1).
                if (_moveState[slot] == 0) _moveState[slot] = 3;
                if (_moveState[slot] == 3) StartMove(slot, layout, member);
                if (_moveState[slot] == 2) { _moving = true; StepMove(slot); }
                continue;
            }
            _moveState[slot] = 0;
            int count = 0;
            if (!BattlePartyWindow.AppendTimeLabel(_labels, ref count, _source.Offsets, layout, slot)) throw new InvalidDataException("Unrepresentable Time label.");
            if (linked) foreach (var label in _labels.AsSpan(0, count)) Glyph(label.Glyph, label.X, label.Y, label.Scale, label.Shadow);
            drawable[slot] = true;
        }
        // 800764ec: 80073f08, 8007500c (the labels), 80074f70, 80073fb8.
        if (!linked) { Lists.LinkPieces(Table, HudEntry); Labels?.LinkLabels(Table, HudEntry); DrawModes(party, mode); Cockpit.Link(Table, HudEntry); return Table; }
        // The command area's frame is built into the fourth label pool (work+3768h), linked after the three slots'.
        if (_moving)
        {
            // 80076710: glyph 52h, then 53h semi-transparent (80043bfc), at the step's place, scale and angle.
            Rotated(0x52, _moveX, _moveY, _moveScaleDrawn, _moveAngleDrawn);
            _scratch.Clear(); _source.Glyphs.EmitRotated(_scratch.Add, 0x53, _moveX, _moveY, _moveScaleDrawn, _moveScaleDrawn, _moveAngleDrawn);
            foreach (var packet in _scratch) { var words = (uint[])packet.Words.Clone(); words[0] |= 0x02000000u; Table.Add(HudEntry, new MenuPacket(words)); }
        }
        else foreach (var member in party)
            if (member.Filled && member.State != 0) { Rotated(0x52, 0x10, 0x98, 0x1000, 0xc00); Rotated(0x53, 0x10, 0x98, 0x1000, 0xc00, shadow: true); break; }
        // The Ap / fuel label (pools 835ch / 83fch), then the AP or fuel digits (pool 6008h + 140h * slot).
        Span<int> rowCounts = stackalloc int[3]; var rows = new PartyWindowGlyph[3][];
        for (int slot = 0; slot < 3; slot++)
        {
            var member = party[slot]; if (!member.Filled) continue;
            int count = 0; rows[slot] = new PartyWindowGlyph[BattlePartyWindow.RowGlyphs];
            if (!BattlePartyWindow.AppendRows(rows[slot], ref count, _source.Columns, _source.Offsets, layout, slot, member.Mounted, member.Selector, member.Hp, member.MaxHp, member.ApStock, member.Fuel))
                throw new InvalidDataException($"Unrepresentable party window values in slot {slot}.");
            rowCounts[slot] = count;
            if (!drawable[slot]) continue;
            int x = _source.Offsets[layout * 3 + slot] + 0x60 * slot;
            if (member.Selector == 1) Glyph(0x90, x + 0x38, 0x27); else if (member.Selector == 2) Glyph(0x91, x + 0x3c, 0x27);
            foreach (var glyph in rows[slot].AsSpan(0, count)) if (IsPoint(glyph.Glyph)) Glyph(glyph.Glyph, glyph.X, glyph.Y);
        }
        // The AP counter (work + 9c8h) while work2 + afh is set.
        if (command is { Counter: true } counted) _ring.LinkCounter(Table, HudEntry, counted.Ap, counted.TurnAp);
        // The HP digits (pool 3a88h + c80h * slot) with the 80072938 shade.
        for (int slot = 0; slot < 3; slot++)
            if (party[slot].Filled) foreach (var glyph in rows[slot].AsSpan(0, rowCounts[slot])) if (!IsPoint(glyph.Glyph)) Glyph(glyph.Glyph, glyph.X, glyph.Y, shade: glyph.Shade);
        // Per filled slot: the portrait (pool 818h + 50h * slot), then for a drawable slot the bar frame and the bar.
        for (int slot = 0; slot < 3; slot++)
        {
            var member = party[slot]; if (!member.Filled) continue;
            int x = _source.Offsets[layout * 3 + slot] + 0x60 * slot;
            Glyph(BattleHudSource.PortraitGlyph + slot, x + 0x1c, 0x14);
            if (!drawable[slot]) continue;
            Glyph(0x52, x + 0x44, 0x24, 0x800); Glyph(0x53, x + 0x44, 0x24, 0x800, shadow: true);
            if (!BattlePartyWindow.Bar(_source.Offsets, layout, slot, member.Selector, member.ApStock, member.Fuel, Math.Max(1, member.MaxFuel), out var bar, out bool shown))
                throw new InvalidDataException($"Unrepresentable bar in slot {slot}.");
            // 80075168 rewrites the bar of selectors 1 and 2; any other keeps the primitive 801e5924 left (empty corners).
            if (!shown) bar = new(0, 0, 0, 0, 0);
            int top = Rgb(bar.Colour), bottom = Grey | Grey << 8 | Grey << 16;
            Table.Add(HudEntry, MenuPacket.ShadedQuad([(bar.X0, bar.Y0), (bar.X1, bar.Y0), (bar.X0, bar.Y1), (bar.X1, bar.Y1)], [top, top, bottom, bottom], false));
        }
        // 80073e88: the command ring.
        if (command is { Ring: true }) _ring.Link(Table, HudEntry);
        // 80073f08 (the lists' window pieces), 8007500c (the labels), 80074eec (the Deathblow input display), 800745ec, 80074d4c.
        Lists.LinkPieces(Table, HudEntry);
        Labels?.LinkLabels(Table, HudEntry);
        Deathblow?.Link(Table, HudEntry);
        Lists.Link(Table, HudEntry);
        Arrows.Link(Table, HudEntry);
        DrawModes(party, mode);
        Cockpit.Link(Table, HudEntry);
        return Table;
    }

    /// <summary>80073fb8: draw mode 8920h, the gauges shown (80075938 marks an idle slot's gauge, work2+7fh+slot, and
    /// links nothing unless the mode is 1), draw mode 8908h.</summary>
    private void DrawModes(ReadOnlySpan<BattleHudMember> party, int mode)
    {
        int page = MenuPacket.Page(_gaugeDepth, 0, _gaugeX, _gaugeY);
        Table.Add(HudEntry, MenuPacket.DrawMode(page, false, false, Window(0, 0, 0x100, 0x100)));
        if (mode == 1)
        {
            int filled = 0; foreach (var member in party) if (member.Filled) filled++;
            for (int slot = 0; slot < 3; slot++)
            {
                var member = party[slot]; if (!member.Filled || member.State != 0) continue;
                if (!BattlePartyWindow.Gauge(_source.Offsets, filled - 1, slot, true, member.Mounted, member.Character, member.Readiness, member.SavedReadiness, member.Fuel, member.MaxFuel, member.Status7c, member.Status84, member.Status86 | member.GearStatus82, out var gauge)) continue;
                Gauge(gauge);
            }
            // Index 3: the command-area gauge (prim 6) of the slot taking its turn, drawn while the command phase is open
            // (work2+cbh -> +82h).
            for (int slot = 0; slot < 3; slot++)
            {
                var member = party[slot]; if (!member.Filled || member.State == 0 || !member.Commanding) continue;
                if (BattlePartyWindow.Gauge(_source.Offsets, filled - 1, slot, false, member.Mounted, member.Character, member.Readiness, member.SavedReadiness, member.Fuel, member.MaxFuel, member.Status7c, member.Status84, member.Status86 | member.GearStatus82, out var gauge)) Gauge(gauge);
            }
        }
        Table.Add(HudEntry, MenuPacket.DrawMode(page, false, false, Window(2 * (_gaugeX & 0x3f), _gaugeY, 0x100, 0x100)));
        // The windows 0..6 whose work2 + b0h + window is set.
        Lists.LinkWindows(Table, HudEntry);
        Labels?.LinkWindows(Table, HudEntry);
    }

    /// <summary>A gauge POLY_GT4 of 801e5924 / 80075938: texels from u = 2 * (x &amp; 3fh) (glyph 5ch's) along the gauge's
    /// width and v .. v + 4 across, the slot's CLUT row, top corners 80h grey, bottom corners black.</summary>
    private void Gauge(in PartyWindowGauge gauge)
    {
        int u = 2 * (_gaugeX & 0x3f), v = _gaugeY & 0xff, u1 = (byte)(2 * (gauge.Width + (_gaugeX & 0x3f)));
        int row = gauge.Clut switch { BattlePartyWindow.ClutNormal => -1, BattlePartyWindow.ClutStatus1000 => -3, BattlePartyWindow.ClutStatus8000 => -2, _ => 0 };
        int top = Normal | Normal << 8 | Normal << 16;
        Table.Add(HudEntry, MenuPacket.ShadedTexturedQuad([(gauge.X0, gauge.Y0), (gauge.X1, gauge.Y1), (gauge.X2, gauge.Y2), (gauge.X3, gauge.Y3)],
            [(u, v), (u1, v), (u, (byte)(v + 4)), (u1, (byte)(v + 4))], [top, top, 0, 0], MenuPacket.Clut(_gaugeClutX, _gaugeClutY + row),
            MenuPacket.Page(_gaugeDepth, 0, _gaugeX, _gaugeY), semi: false, raw: false));
    }

    /// <summary>A glyph through 80025fa8 (rotated and scaled), then 80076c34 for a shadow.</summary>
    private void Rotated(int glyph, int x, int y, int scale, int angle, bool shadow = false)
    {
        _scratch.Clear(); _source.Glyphs.EmitRotated(_scratch.Add, glyph, x, y, scale, scale, angle);
        foreach (var packet in _scratch) Table.Add(HudEntry, shadow ? Shadowed(packet) : packet);
    }

    private static MenuPacket Shadowed(MenuPacket packet)
    {
        var words = (uint[])packet.Words.Clone();
        words[0] = 0x2eu << 24 | Shadow | Shadow << 8 | Shadow << 16; words[4] |= 0x40u << 16;
        return new MenuPacket(words);
    }

    private static bool IsPoint(int glyph) => glyph is >= 0x83 and <= 0x8c;
    private static int Rgb(int colour) => colour >> 16 & 0xff | colour & 0xff00 | (colour & 0xff) << 16;

    /// <summary>SetDrawMode's texture window (80045c10) from a rectangle: offsets x / 8, y / 8, masks (-w &amp; ffh) / 8,
    /// (-h &amp; ffh) / 8.</summary>
    private static uint Window(int x, int y, int width, int height) =>
        (uint)((-width & 0xff) >> 3 | ((-height & 0xff) >> 3) << 5 | ((x & 0xff) >> 3) << 10 | ((y & 0xff) >> 3) << 15);

    /// <summary>A glyph as the battle builds it (80076a10 full size, 80076a6c at 800h: 8002675c), then 80076c34 for a
    /// shadow (semi-transparent, shaded 40h grey, blend rate 2) or 80072938's HP shade (level 1 80h,80h,0 and level 2 80h,0,0,
    /// the raw bit cleared); linked quad by quad in order (800728b8).</summary>
    private void Glyph(int glyph, int x, int y, int scale = 0x1000, bool shadow = false, int shade = 0)
    {
        _scratch.Clear(); _source.Glyphs.Emit(_scratch.Add, glyph, x, y, scale);
        foreach (var packet in _scratch)
        {
            if (shadow) { Table.Add(HudEntry, Shadowed(packet)); continue; }
            var words = (uint[])packet.Words.Clone();
            if (shade != 0) words[0] = 0x2cu << 24 | (shade == 1 ? 0x008080u : 0x000080u);
            Table.Add(HudEntry, new MenuPacket(words));
        }
    }
}
