# SPDX-License-Identifier: AGPL-3.0-only
"""Export owned-retail cases for the locomotion and resource half of the Battling fighter tick.

Runs the retail routines of the Battling program (disc file 35 at 8006faf0) in
Unicorn on injected fighter records (player 1 at 8009872c, player 2 at
80097010, 0x171c bytes each) and globals, and writes the cases that
XenoDomainContracts replays through runtime/battling/BattlingFighterRules:

  queue 8007639c / 800763e4 / 80076424, per-tick reset 800764cc, quick-step
  test 800767c8, input 80076884, heat 80073e2c, timers 80077038, hit reaction
  80077770 (with 80077584 and 8007762c), commands 80077a9c, velocity 80078194,
  push point 80078704, push 80078920, ground 80078d20.

The harness, the kernel image and the modelled geometry coprocessor are those
of validate_battling_math.py. Kernel rand, sin, cos, ratan2, SquareRoot0, the
pad helpers 80035734 / 80035884 / 800358a0 and the program helpers run for
real. The presentation calls 8008eb4c, 8008ebd0, 8008ed6c, 8007d190 and
800776a8 are intercepted at their entry, recorded with their arguments and
returned from; 8007e894 (text cursor) is intercepted and its arguments
asserted.

Every case fills both records with random bytes, then with plausible values
for the modelled fields. The whole 2 MB of RAM is compared before and after
the call: a changed byte outside the routine's stack must belong to a modelled
field or global. Every data read is watched as well: it must fall on a
modelled field or global, a pointer the harness set, or a listed table (a
write hook cannot be used: Unicorn then faults in the modelled coprocessor
stores). Coverage is the share of the routine's
instruction addresses that executed.

Original tables, terrain cells and the exported cases stay local.
"""
import argparse
import json
import math
import random
import struct
import sys
from pathlib import Path

from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_READ
from unicorn.mips_const import UC_MIPS_REG_A0, UC_MIPS_REG_A1, UC_MIPS_REG_A2, UC_MIPS_REG_A3, UC_MIPS_REG_PC, UC_MIPS_REG_RA, UC_MIPS_REG_S2

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import validate_battling_math as base
from oracle.xenogears_disc import XenogearsDisc, unpack

PHYSICAL = base.PHYSICAL
RECORDS = (0x8009872c, 0x80097010)
RECORD_SIZE = 0x171c
REST_ENTRY = 0x8009264c
COMBO_TREE, COMBO_NAMES = 0x80091178, 0x80091198
DIGITAL_X, DIGITAL_Y = 0x8005020c, 0x8005021c
PAD_STATE = 0x800625fc
PAD_HELD, PAD_PRESSED, PAD_AXIS_X, PAD_AXIS_Y = (0x80059570, 0x80059574), (0x8005948c, 0x80059490), (0x80059430, 0x80059434), (0x80059438, 0x8005943c)
READOUTS = 0x80096fb8
TERRAIN_SCRATCH = (0x80092768, 0x80092770)
# Scratch: per fighter a rule record, a parameter block and a combo table; then call arguments.
GEAR_DATA, ARGUMENTS = 0x80181000, 0x80182000
PUSH, POP, CLEAR, RESET, STEP, INPUT, HEAT, TIMERS, REACTION, COMMANDS, VELOCITY, SELECT, PUSH_APART, GROUND = (
    0x8007639c, 0x800763e4, 0x80076424, 0x800764cc, 0x800767c8, 0x80076884, 0x80073e2c, 0x80077038, 0x80077770, 0x80077a9c, 0x80078194, 0x80078704,
    0x80078920, 0x80078d20)
SOUND, GEAR_SOUND, STOP_GEAR_SOUND, EFFECT, RUMBLE, TEXT_CURSOR = 0x8008eb4c, 0x8008ebd0, 0x8008ed6c, 0x8007d190, 0x800776a8, 0x8007e894
# Instruction ranges counted for coverage.
ROUTINES = {
    'queue': ((PUSH, 0x80076438),), 'reset': ((RESET, 0x8007661c),), 'step': ((STEP, INPUT),), 'input': ((INPUT, TIMERS),), 'heat': ((HEAT, 0x80073f34),),
    'timers': ((TIMERS, 0x80077584),), 'reaction': ((0x80077584, RUMBLE), (REACTION, 0x80077a38)), 'commands': ((0x80077a38, 0x80078154),),
    'velocity': ((VELOCITY, SELECT),), 'select': ((SELECT, PUSH_APART),), 'push': ((PUSH_APART, GROUND),), 'ground': ((GROUND, 0x80078e94),)}

VECTOR = ('x', 'y', 'z')


def _fields():
    fields = []

    def add(name, offset, fmt):
        fields.append((name, offset, fmt))

    def vector(name, offset, words=3):
        for index in range(words):
            add(f'{name}_{"xyzw"[index]}', offset + index * 4, 'i')

    vector('position', 0x00, 4)
    vector('velocity', 0x10)
    vector('impulse', 0x20)
    vector('lunge', 0x30)
    for name, offset, fmt in (('ground_speed', 0x40, 'i'), ('lunge_speed', 0x44, 'i'), ('stick_magnitude', 0x48, 'i'), ('animation', 0x4c, 'B'),
                              ('started_animation', 0x4e, 'B'), ('animation_rate', 0x4f, 'B'), ('event_frame', 0x50, 'h'), ('walk_rate', 0x52, 'B'),
                              ('facing', 0x54, 'i'), ('move_direction', 0x58, 'i')):
        add(name, offset, fmt)
    vector('previous_position', 0x6c, 4)
    for name, offset, fmt in (('combo_entry', 0x84, 'P'), ('ramp_left', 0x88, 'i'), ('ramp_up', 0x8c, 'i'), ('ramp_right', 0x90, 'i'), ('ramp_down', 0x94, 'i'),
                              ('ramp_rise', 0x98, 'i'), ('ramp_fall', 0x9c, 'i'), ('speed_factor', 0xa0, 'h'), ('boost_heat', 0xac, 'i'),
                              ('ground_height', 0xb0, 'i'), ('hp', 0xb4, 'h'), ('heat', 0xb6, 'h'),
                              ('shown_hp', 0xb8, 'h'), ('overheat_damage', 0xba, 'h'), ('max_hp', 0xbc, 'h'), ('shot_heat', 0xbe, 'h'), ('hp_bar', 0xc0, 'B'),
                              ('previous_hp_bar', 0xc1, 'B'), ('hp_bar_flash', 0xc2, 'B'), ('step_timer', 0xc3, 'B'), ('locomotion', 0xc4, 'B'),
                              ('action', 0xc5, 'B'), ('previous_locomotion', 0xc6, 'B'), ('hit_stun', 0xc8, 'h'), ('down_timer', 0xca, 'h'),
                              ('control_angle_base', 0xcc, 'h'), ('control_angle', 0xce, 'h'), ('flags', 0xd0, 'I'), ('marks', 0xd4, 'I'),
                              ('stagger', 0xe8, 'i'), ('melee_hit', 0xec, 'B'), ('chain_hits', 0xf0, 'h'), ('turn_offset', 0xfc, 'i'), ('pending_reaction', 0x100, 'i'),
                              ('attack_damage', 0x644, 'i'), ('base_facing', 0x648, 'i'), ('nearest_shot_distance', 0x8f4, 'i'), ('surface_timer', 0x90b, 'B'),
                              ('attack_facing', 0x90c, 'h'), ('held_animation', 0x90e, 'B'), ('overheat_alarm', 0x910, 'B'), ('combo_lock', 0x914, 'h'),
                              ('stagger_load', 0x916, 'h'), ('hit_flash', 0x918, 'B')):
        add(name, offset, fmt)
    vector('body_bottom', 0x92c, 4)
    vector('body_top', 0x93c, 4)
    vector('body_centre', 0x94c)
    vector('previous_body_top', 0x95c, 4)
    add('damage_taken', 0x970, 'i')
    vector('hit_position', 0x974)
    for name, offset in (('animation_frame', 0x998), ('frames_advanced', 0x99a), ('blend', 0x99c), ('animation_clock', 0x99e)):
        add(name, offset, 'h')
    for index in range(32):
        add(f'queue_{index}', 0x9a0 + index, 'B')
    for name, offset, fmt in (('queue_write', 0x9c0, 'B'), ('queue_read', 0x9c1, 'B'), ('queue_count', 0x9c2, 'B'), ('combo_state', 0x9c3, 'B'),
                              ('move_speed', 0x15f0, 'h'), ('animation_speed', 0x15f2, 'h'), ('base_animation_speed', 0x15f4, 'h'),
                              ('shot_overheat_damage', 0x1654, 'i'), ('boost_overheat_damage', 0x1658, 'i'), ('shots_fired', 0x165c, 'i'),
                              ('attack_presses', 0x1660, 'i'), ('hits_taken', 0x1668, 'h')):
        add(name, offset, fmt)
    return fields


FIELDS = _fields()
FIELD_INDEX = {name: index for index, (name, _, _) in enumerate(FIELDS)}
SIZE = {'i': 4, 'I': 4, 'P': 4, 'h': 2, 'B': 1}
# Pointers the harness sets and the rules follow: combo table, opponent, parameter block, rule record; and the two setup bytes of the Gear.
POINTERS = {0x80: 4, 0xd8: 4, 0x8fc: 4, 0x1600: 4, 0x909: 1, 0x90a: 1}
GLOBALS = [('distance_xz', 0x8009284c, 'i'), ('distance', 0x80092850, 'i'), ('bearing', 0x80092934, 'i'), ('game_kind', 0x800928c8, 'i'),
           ('program_state', 0x80092790, 'i'), ('hp_floor', 0x800928c4, 'B'), ('tether', 0x80092884, 'B'), ('camera_side', 0x800928f4, 'B'),
           ('motion_speed', 0x8009292c, 'i'), ('control_enabled', 0x800928d4, 'B'), ('camera_divisor', 0x8009287c, 'B'), ('seed', base.SEED, 'I'),
           ('readout_0_state', READOUTS, 'N'), ('readout_0_damage', READOUTS + 4, 'B'), ('readout_1_state', READOUTS + 20, 'N'), ('readout_1_damage', READOUTS + 24, 'B')]
GLOBAL_INDEX = {name: index for index, (name, _, _) in enumerate(GLOBALS)}
GEAR_FIELDS = ['id', 'class_bits', 'power_percent', 'shot_power', 'body_radius'] + [f'damage_{state}' for state in range(15)] + [
    f'combo_{state}_{part}' for state in range(15) for part in ('attack', 'lunge', 'trail', 'class')] + [
    # The rule bytes the Perfect Works Build rebalance reads (+2 HP, +0x1b..+0x1f); retail reads none of them in these routines.
    'hp', 'boost_heat', 'ramp_rise', 'ramp_fall', 'shot_heat_eighths', 'knock_down_load']
EVENT_KINDS = {SOUND: 0, GEAR_SOUND: 1, STOP_GEAR_SOUND: 2, EFFECT: 3, RUMBLE: 4}
ANCHORS = {0: 1, 0x93c: 2}


class Oracle:
    def __init__(self, executable, overlay):
        self.retail = retail = base.Retail(executable, overlay)
        self.cpu = cpu = retail.cpu
        self.names = retail.peek(COMBO_NAMES, '15I')
        assert len(set(self.names)) == 15 and 0 not in self.names
        self.executed, self.events, self.faults, self.watching = set(), [], [], False
        self.field_bytes = set()
        for _, offset, fmt in FIELDS:
            self.field_bytes.update(range(offset, offset + SIZE[fmt]))
        self.pointer_bytes = set()
        for offset, size in POINTERS.items():
            self.pointer_bytes.update(range(offset, offset + size))
        self.global_bytes = set()
        for _, address, fmt in GLOBALS:
            self.global_bytes.update(range(address, address + SIZE.get(fmt, 4)))
        # Program and kernel data the routines may read besides the records and the modelled globals.
        self.tables = [(COMBO_TREE, COMBO_TREE + 32), (COMBO_NAMES, COMBO_NAMES + 60), (0x8006fd20, 0x8006fd4c), (base.TERRAIN_POINTER, base.TERRAIN_POINTER + 4),
                       TERRAIN_SCRATCH, (base.TERRAIN, base.TERRAIN + 0x10010), (GEAR_DATA, GEAR_DATA + 0x400), (ARGUMENTS, ARGUMENTS + 0x100),
                       (base.SINE_TABLE, base.SINE_TABLE + 0x4000), (base.ROOT_TABLE, base.ROOT_TABLE + 384), (base.INVERSE_ROOT_TABLE, base.INVERSE_ROOT_TABLE + 384),
                       (base.OCTANT_TABLE, base.OCTANT_TABLE + 2050), (DIGITAL_X, DIGITAL_X + 32), (PAD_STATE, PAD_STATE + 0x44),
                       (0x8005948c, 0x80059494), (0x80059570, 0x80059578), (0x80059430, 0x80059440)]
        self.writable = [TERRAIN_SCRATCH, (ARGUMENTS, ARGUMENTS + 0x100)]
        cpu.hook_add(UC_HOOK_CODE, self._step, begin=HEAT, end=0x80078e94)
        for address in (*EVENT_KINDS, TEXT_CURSOR):
            cpu.hook_add(UC_HOOK_CODE, self._presentation, begin=address, end=address)
        cpu.hook_add(UC_HOOK_MEM_READ, self._read)

    def _step(self, cpu, address, size, user):
        self.executed.add(address)

    def _owner(self, pointer):
        for index, record in enumerate(RECORDS):
            if record <= pointer < record + RECORD_SIZE:
                return index, pointer - record
        return None, None

    def _presentation(self, cpu, address, size, user):
        a0, a1, a2, a3 = (cpu.reg_read(register) for register in (UC_MIPS_REG_A0, UC_MIPS_REG_A1, UC_MIPS_REG_A2, UC_MIPS_REG_A3))
        if address == TEXT_CURSOR:
            self.cursor.append((a0, a1))
        elif address == SOUND:
            self.events.append([0, 0xff, 0, a0, 0])
        elif address == GEAR_SOUND:
            fighter, zero = self._owner(a0)
            owner, anchor = self._owner(a2)
            assert zero == 0 and owner == fighter and anchor in ANCHORS, f'8008ebd0 arguments {a0:#x} {a2:#x}'
            self.events.append([1, fighter, ANCHORS[anchor], a1, a3])
        elif address == STOP_GEAR_SOUND:
            fighter, zero = self._owner(a0)
            assert zero == 0
            self.events.append([2, fighter, 0, a1, 0])
        elif address == EFFECT:
            fighter, anchor = self._owner(a0)
            assert anchor in ANCHORS, f'8007d190 position {a0:#x}'
            self.events.append([3, fighter, ANCHORS[anchor], a1, 0])
        else:
            fighter, zero = self._owner(a0)
            assert zero == 0
            self.events.append([4, fighter, 0, a1, 0])
        cpu.reg_write(UC_MIPS_REG_PC, cpu.reg_read(UC_MIPS_REG_RA))

    def _listed(self, ranges, address, size):
        return any(begin <= address and address + size <= end for begin, end in ranges)

    def _written(self, before, after):
        """Every byte of RAM the call changed, outside its stack, must be a modelled field or global."""
        if before == after:
            return
        for page in range(0, len(before), 0x1000):
            if before[page:page + 0x1000] == after[page:page + 0x1000]:
                continue
            for offset in range(page, page + 0x1000):
                if before[offset] == after[offset]:
                    continue
                address = offset | 0x80000000
                if base.STACK - 0x1000 <= address < base.STACK:
                    continue
                index, field = self._owner(address)
                if index is not None:
                    if field not in self.field_bytes:
                        self.faults.append(f'write of unmodelled record byte +{field:#x}')
                elif address not in self.global_bytes and not self._listed(self.writable, address, 1):
                    self.faults.append(f'write of unmodelled memory {address:#x}')

    def _read(self, cpu, access, address, size, value, user):
        if not self.watching:
            return
        address |= 0x80000000
        if base.STACK - 0x1000 <= address < base.STACK:
            return
        index, offset = self._owner(address)
        if index is not None:
            if not all(offset + step in self.field_bytes or offset + step in self.pointer_bytes for step in range(size)):
                self.faults.append(f'read of unmodelled record byte +{offset:#x} ({size})')
        elif not all(address + step in self.global_bytes for step in range(size)) and not self._listed(self.tables, address, size):
            self.faults.append(f'read of unlisted memory {address:#x} ({size})')

    def run(self, entry, *arguments):
        self.events, self.cursor, self.faults = [], [], []
        before = bytes(self.cpu.mem_read(0, 0x200000))
        self.watching = True
        # The main task's $s2 (800852c4: the 8002c59c object) stays live in the fight routines; the Perfect Works rebalanced
        # stagger clamp stores at its +0xc8 (800770bc). It is pointed into the ignored stack window, below any frame.
        self.cpu.reg_write(UC_MIPS_REG_S2, base.STACK - 0xf00)
        result = self.retail.call(entry, *arguments, count=400000)
        self.watching = False
        self._written(before, bytes(self.cpu.mem_read(0, 0x200000)))
        assert self.retail.finished, f'{entry:#x} did not return'
        assert not self.faults, f'{entry:#x}: ' + '; '.join(sorted(set(self.faults)))
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('disc', type=Path)
    parser.add_argument('--export-cases', type=Path, required=True)
    parser.add_argument('--cases', type=int, default=2500, help='cases per routine')
    parser.add_argument('--show-uncovered', action='store_true')
    args = parser.parse_args()
    with XenogearsDisc(args.disc) as disc:
        executable, overlay, terrain_file = disc.executable(), unpack(disc.file(35)), unpack(disc.file(48))
    oracle = Oracle(executable, overlay)
    retail = oracle.retail
    poke, peek, cpu = retail.poke, retail.peek, retail.cpu
    generator = random.Random(0xf167)
    rnd, pick, chance = generator.randint, generator.choice, lambda share: generator.random() < share
    octant = retail.table(base.OCTANT_TABLE, 1025)
    load = retail.load
    digital_x, digital_y = list(executable[2048 + DIGITAL_X - load:][:16]), list(executable[2048 + DIGITAL_Y - load:][:16])
    combo_tree = peek(COMBO_TREE, '32B')
    assert max(combo_tree) == 14

    # Terrains: the retail arena and a synthetic one with every surface class everywhere.
    real = list(struct.unpack_from('<16384I', terrain_file, 0))
    synthetic = [(rnd(-100, 20) & 0xffff) | generator.getrandbits(8) << 16 | generator.randrange(4) << 24 | generator.getrandbits(4) << 28 for _ in range(0x4000)]
    terrains = [real, synthetic]
    loaded, images = [None], {}

    def use_terrain(index):
        if loaded[0] == index:
            return
        if index not in images:
            cells = terrains[index]
            poke(base.TERRAIN, f'{len(cells)}I', *cells)
            poke(base.TERRAIN + 0x10000, '8I', *[0] * 8)
            poke(base.TERRAIN_POINTER, 'I', base.TERRAIN)
            retail.call(base.TERRAIN_LOAD, base.TERRAIN, 0, count=0x4000 * 16, until=base.TERRAIN_LOAD_END)
            assert retail.finished
            images[index] = bytes(cpu.mem_read(base.TERRAIN & PHYSICAL, 0x10020))
        cpu.mem_write(base.TERRAIN & PHYSICAL, images[index])
        loaded[0] = index

    def ground_at(x, z):
        poke(ARGUMENTS, '3i', x, 0, z)
        return retail.call(base.HEIGHT, ARGUMENTS, 1)

    def gear_address(index):
        return GEAR_DATA + index * 0x100

    def random_gear():
        gear = dict(id=pick((rnd(0, 48), rnd(0, 48), 0x29)), class_bits=rnd(0, 7), power_percent=pick((100, 100, 100, rnd(-300, 300), rnd(-32768, 32767))),
                    shot_power=pick((0, 20, rnd(1, 255))), body_radius=pick((32, 40, 48, 48, 64, 80, 96, rnd(0, 255))))
        for state in range(15):
            gear[f'damage_{state}'] = pick((10, 20, 25, 0x80, rnd(0, 255)))
            gear[f'combo_{state}_attack'] = 0 if chance(0.25) or state == 0 and chance(0.8) else rnd(1, 0x1e)
            gear[f'combo_{state}_lunge'] = pick((0, 1, 1, rnd(0, 255)))
            gear[f'combo_{state}_trail'], gear[f'combo_{state}_class'] = rnd(0, 255), rnd(0, 255)
        gear.update(hp=pick((1000, 1500, rnd(0, 0xffff))), boost_heat=pick((0, 8, rnd(0, 255))), ramp_rise=rnd(0, 255), ramp_fall=rnd(0, 255),
                    shot_heat_eighths=rnd(0, 255), knock_down_load=pick((0x26, 0x30, 0x40, rnd(0, 255))))
        return gear

    def write_gear(index, gear):
        address = gear_address(index)
        cpu.mem_write(address & PHYSICAL, generator.randbytes(0x100))
        poke(address, 'h', gear['power_percent'])
        poke(address + 9, '15B', *[gear[f'damage_{state}'] for state in range(15)])
        poke(address + 0x18, 'B', gear['shot_power'])
        poke(address + 2, 'H', gear['hp'])
        poke(address + 0x1b, '5B', gear['boost_heat'], gear['ramp_rise'], gear['ramp_fall'], gear['shot_heat_eighths'], gear['knock_down_load'])
        poke(address + 0x40 + 3, 'B', gear['body_radius'])
        poke(address + 0x80, '60B', *[gear[f'combo_{state}_{part}'] for state in range(15) for part in ('attack', 'lunge', 'trail', 'class')])

    def angle():
        return pick((rnd(-0x800, 0x800), rnd(-0x800, 0x800), rnd(-0x8000, 0x7fff), pick((0, 0x400, 0x800, -0x800, 0xc00))))

    def timer(limit):
        return pick((0, 0, 0, 1, rnd(0, limit)))

    def random_fighter(index, near=None):
        """Plausible values of every modelled field."""
        f = {}
        if near is None:
            turn, reach = generator.random() * 2 * math.pi, pick((rnd(0, 0x3d00), rnd(0x3c00, 0x3ec0)))
            x, z = 0x3f80 + round(math.cos(turn) * reach), 0x3f80 + round(math.sin(turn) * reach)
        else:
            reach, turn = pick((rnd(0, 0x80), rnd(0, 0x200), rnd(0, 0x500))), generator.random() * 2 * math.pi
            x, z = near[0] + round(math.cos(turn) * reach), near[1] + round(math.sin(turn) * reach)
            if math.hypot(x - 0x3f80, z - 0x3f80) > 0x3ec0:
                x, z = near
        ground = ground_at(x, z)
        y = pick((ground, ground, ground - rnd(0, 0x30), ground - rnd(0, 0x400), ground + rnd(0, 0x40)))
        f.update(position_x=x, position_y=y, position_z=z, position_w=rnd(-2**31, 2**31 - 1), ground_height=pick((ground, ground, y, ground + rnd(-0x40, 0x40))))
        for name, limit in (('velocity', 0x180), ('impulse', 0x100), ('lunge', 0x80)):
            for axis in VECTOR:
                f[f'{name}_{axis}'] = pick((0, rnd(-limit, limit), rnd(-limit, limit)))
        f['velocity_y'] = pick((0, 10, rnd(-0x100, 0x100), rnd(0x40, 0x180)))
        f.update(ground_speed=pick((0, 66, 132, rnd(0, 0x200))), lunge_speed=pick((0, 0, 0x40, rnd(0, 0x200), rnd(-0x200, 0x200))),
                 stick_magnitude=pick((0, 0x100, rnd(0x30, 0x100))), animation=pick((rnd(0, 0x11), rnd(0, 0x30), 9)), started_animation=pick((rnd(0, 0x30), 0xff)),
                 animation_rate=rnd(0, 255), event_frame=rnd(-1, 100), walk_rate=rnd(0, 255), facing=angle(), move_direction=pick((0, angle())))
        f.update(previous_position_x=x + rnd(-0x100, 0x100), previous_position_y=y + rnd(-0x100, 0x100), previous_position_z=z + rnd(-0x100, 0x100),
                 previous_position_w=rnd(-2**31, 2**31 - 1), combo_entry=rnd(-1, 14))
        for ramp in ('ramp_left', 'ramp_up', 'ramp_right', 'ramp_down'):
            f[ramp] = pick((0, 0, 0x100, rnd(0, 0x100)))
        f.update(ramp_rise=pick((0x10, 0x10, 0x10, rnd(-0x40, 0x40))), ramp_fall=pick((0x10, 0x10, 0x10, rnd(-0x40, 0x40))))
        max_hp = pick((300, 300, 300, rnd(1, 2000)))
        hp = pick((max_hp, rnd(0, max_hp), rnd(0, 40), 0, 1))
        f.update(hp=hp, heat=pick((0, rnd(0, 0x1000), rnd(0xfc0, 0x1000), rnd(0, 8))), shown_hp=pick((hp, hp, rnd(0, max_hp))),
                 overheat_damage=pick((0, 0, rnd(0, 60))), max_hp=max_hp, shot_heat=0x480, hp_bar=rnd(0, 255), previous_hp_bar=rnd(0, 255),
                 hp_bar_flash=pick((0, 0xf0, rnd(0, 15) << 4, rnd(0, 255))), step_timer=pick((0, 0, 0, rnd(0, 6), rnd(0, 255))),
                 locomotion=pick((0, 0, 1, 1, 2, 3, 4, 4, 5, rnd(0, 7))), action=pick((0, 0, 0, 2, 2, 4, rnd(0, 5))), previous_locomotion=rnd(0, 5),
                 hit_stun=timer(40), down_timer=timer(0x3c), control_angle_base=pick((0x400, -0x400, rnd(-0x800, 0x800))))
        f['control_angle'] = pick((f['control_angle_base'], -f['control_angle_base'], 0))
        flags = 0
        for bit, share in ((0x1, .3), (0x2, .3), (0x4, .25), (0x40, .04), (0x80, .1), (0x100, .3), (0x200, .1), (0x400, .2), (0x800, .4), (0x1000, .3),
                           (0x2000, .1), (0x4000, .1), (0x8000, .45), (0x10000, .3), (0x20000, .5), (0x40000, .7), (0x80000, .3), (0x800000, .08),
                           (0x1000000, .35), (0x2000000, .2), (0x4000000, .2), (0x10000000, .2), (0x80000000, .1)):
            if chance(share):
                flags |= bit
        flags |= pick((0, 1, 2, 2, rnd(0, 7))) << 3 | pick((1, 2, 3, rnd(0, 7))) << 20 | rnd(0, 3) << 29
        if (index == 1) != chance(0.08):
            flags |= 0x8000000
        f.update(flags=flags, marks=rnd(0, 0x7f) | (generator.getrandbits(32) if chance(0.1) else 0), stagger=pick((0, 0, 0, rnd(0, 0x30), rnd(-5, 100))),
                 chain_hits=pick((0, rnd(0, 6))), turn_offset=pick((0, 0, angle(), f['move_direction'] + 0x800, f['move_direction'] + rnd(-0x180, 0x180))),
                 pending_reaction=0, attack_damage=rnd(0, 100), base_facing=angle(), nearest_shot_distance=rnd(0, 0x4000), surface_timer=rnd(0, 15),
                 attack_facing=rnd(-0x8000, 0x7fff), held_animation=pick((0, 2, 9, 0xf, 0x10, rnd(0, 0x30))), overheat_alarm=pick((0, 0, rnd(0, 20))),
                 combo_lock=timer(15), stagger_load=pick((0, rnd(0, 0x40))), hit_flash=rnd(0, 255))
        bottom_y = y - 0x38 + rnd(-8, 8)
        top_y = bottom_y - pick((rnd(0x100, 0x300), rnd(-0x40, 0x300)))
        f.update(body_bottom_x=x + rnd(-0x40, 0x40), body_bottom_y=bottom_y, body_bottom_z=z + rnd(-0x40, 0x40), body_bottom_w=rnd(-2**31, 2**31 - 1),
                 body_top_x=x + rnd(-0x80, 0x80), body_top_y=top_y, body_top_z=z + rnd(-0x80, 0x80), body_top_w=rnd(-2**31, 2**31 - 1),
                 previous_body_top_w=rnd(-2**31, 2**31 - 1), damage_taken=pick((0, 0, rnd(0, 60), rnd(0, 400))))
        for axis in VECTOR:
            f[f'body_centre_{axis}'] = (f[f'body_bottom_{axis}'] + f[f'body_top_{axis}']) // 2
            f[f'previous_body_top_{axis}'] = f[f'body_top_{axis}'] + rnd(-0x40, 0x40)
        f.update(hit_position_x=x + rnd(-0x100, 0x100), hit_position_y=rnd(top_y - 0x40, bottom_y + 0x40) if top_y <= bottom_y else bottom_y, hit_position_z=z + rnd(-0x100, 0x100),
                 animation_frame=rnd(0, 60), frames_advanced=rnd(0, 3), blend=rnd(0, 8), animation_clock=rnd(0, 960))
        commands = pick(((1, 2, 3, 4, 5), (1, 2), (0, 1, 2, 3, 4, 5, 6, 7)))
        for slot in range(32):
            f[f'queue_{slot}'] = pick(commands)
        count = pick((0, 0, 1, 1, 2, rnd(0, 32), 31, 32))
        read = rnd(0, 255)
        f.update(queue_read=read, queue_count=count, queue_write=(read + count) & 0xff, combo_state=pick((0, 0, rnd(0, 14))), move_speed=pick((48, 48, rnd(0, 96))),
                 animation_speed=pick((352, 352, 352, 288, rnd(0, 1024), rnd(-1024, 1024))), base_animation_speed=pick((352, 352, 288, rnd(0, 1024))),
                 shot_overheat_damage=rnd(0, 300), boost_overheat_damage=rnd(0, 300), shots_fired=rnd(0, 50), attack_presses=rnd(0, 200), hits_taken=rnd(0, 50),
                 speed_factor=pick((100, 100, rnd(50, 150))), boost_heat=pick((0, rnd(0, 0x40))), melee_hit=pick((0, 0, 1)))
        assert set(f) == set(FIELD_INDEX), set(FIELD_INDEX) ^ set(f)
        return f

    def random_globals(first, second):
        dx, dy, dz = (first[f'position_{axis}'] - second[f'position_{axis}'] for axis in VECTOR)
        flat, full = round(math.hypot(dx, dz)), round(math.sqrt(dx * dx + dy * dy + dz * dz))
        return dict(distance_xz=pick((flat, flat, rnd(0, 0x400), rnd(0x1f0, 0x210), rnd(0xf0, 0x110))), distance=pick((full, rnd(0, 0x500), rnd(0x270, 0x290))),
                    bearing=pick((round(math.atan2(dx, dz) * 2048 / math.pi), angle())), game_kind=pick((0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7)),
                    program_state=pick((1, 1, 1, 1, 4, 5, 7)), hp_floor=pick((0, 0, 1)), tether=pick((0, 0, 1)), camera_side=pick((0, 0, 0, 1, 1, 1, rnd(0, 255))),
                    motion_speed=pick((0x100, 0x100, 0x60, 0x80, 0xbb, 0x180, 0x200, 0x300, 0x400)), control_enabled=rnd(0, 1),
                    camera_divisor=pick((0x64, 1, 2, 3, 4, 5, 6, rnd(0, 255))), seed=generator.getrandbits(32), readout_0_state=rnd(0, 14),
                    readout_0_damage=rnd(0, 255), readout_1_state=rnd(0, 14), readout_1_damage=rnd(0, 255))

    def write_fighter(index, fighter, gear):
        record = RECORDS[index]
        cpu.mem_write(record & PHYSICAL, generator.randbytes(RECORD_SIZE))
        for name, offset, fmt in FIELDS:
            value = fighter[name]
            if fmt == 'P':
                poke(record + offset, 'I', REST_ENTRY if value < 0 else gear_address(index) + 0x80 + value * 4)
            else:
                poke(record + offset, fmt, value & 0xffffffff if fmt == 'I' else base.s32(value) if fmt == 'i' else value)
        address = gear_address(index)
        poke(record + 0x80, 'I', address + 0x80)
        poke(record + 0xd8, 'I', RECORDS[1 - index])
        poke(record + 0x8fc, 'I', address + 0x40)
        poke(record + 0x1600, 'I', address)
        poke(record + 0x909, '2B', gear['id'], gear['class_bits'])

    def read_fighter(index):
        record, values = RECORDS[index], []
        for name, offset, fmt in FIELDS:
            value = peek(record + offset, 'I' if fmt == 'P' else fmt)[0]
            if fmt == 'P':
                entry = value - gear_address(index) - 0x80
                assert value == REST_ENTRY or entry % 4 == 0 and 0 <= entry < 60, f'+0x84 holds {value:#x}'
                value = -1 if value == REST_ENTRY else entry // 4
            values.append(value)
        return values

    def write_globals(values):
        for name, address, fmt in GLOBALS:
            if fmt == 'N':
                poke(address, 'I', oracle.names[values[name]])
            else:
                poke(address, fmt, values[name])

    def read_globals():
        values = []
        for name, address, fmt in GLOBALS:
            value = peek(address, 'I' if fmt == 'N' else fmt)[0]
            values.append(oracle.names.index(value) if fmt == 'N' else value)
        return values

    def changes(before, after):
        return [item for index, (old, new) in enumerate(zip(before, after)) if old != new for item in (index, new)]

    cases = {name: [] for name in ROUTINES}
    coverage = {name: set() for name in ROUTINES}
    modelled = sorted(oracle.field_bytes)

    def case(routine, entry, arguments, subject, adjust, extra=None, terrain=None):
        """Builds a pair of fighters and the globals, lets adjust() shape them, runs the routine and records the case."""
        index = generator.randrange(2) if terrain is None else terrain
        use_terrain(index)
        gears = [random_gear(), random_gear()]
        first = random_fighter(0)
        second = random_fighter(1, near=(first['position_x'], first['position_z']) if chance(0.7) else None)
        fighters = [first, second]
        values = random_globals(first, second)
        context = dict(fighters=fighters, gears=gears, globals=values, me=fighters[subject], other=fighters[1 - subject], gear=gears[subject], subject=subject)
        adjust(context)
        for slot in range(2):
            write_gear(slot, gears[slot])
            write_fighter(slot, fighters[slot], gears[slot])
        write_globals(values)
        setup = extra(context) if extra else None
        before = [read_fighter(0), read_fighter(1)]
        before_globals = read_globals()
        oracle.executed = set()
        result = oracle.run(entry, *arguments(context))
        coverage[routine] |= oracle.executed
        after = [read_fighter(0), read_fighter(1)]
        record = dict(s=subject, t=index, g=[[gear[name] for name in GEAR_FIELDS] for gear in gears], f=before, m=before_globals,
                      d=[changes(before[0], after[0]), changes(before[1], after[1]), changes(before_globals, read_globals())], e=[value for event in oracle.events for value in event], r=result)
        if setup is not None:
            record['a'] = setup
        cases[routine].append(record)
        return record, context

    def nothing(context):
        pass

    count = args.cases

    # Queue 8007639c / 800763e4 / 80076424.
    # The Perfect Works Build rebalance moves the push and pop up a word (80076398 / 800763dc) and stores a zero word at
    # +0x9c0 where retail calls the clear (the same four bytes), so its clear has no routine to run.
    queue_entries, operations = ((0x80076398, 0x800763dc), 2) if base.rebalanced(overlay) else ((PUSH, POP, CLEAR), 3)
    for number in range(count):
        operation = number % operations
        command = rnd(0, 255)
        entry = queue_entries[operation]
        case('queue', entry, lambda c: (RECORDS[c['subject']], command), generator.randrange(2), nothing, extra=lambda c: [operation, command])

    # Per-tick reset 800764cc.
    for number in range(count):
        record, _ = case('reset', RESET, lambda c: (RECORDS[c['subject']],), generator.randrange(2), nothing)
        flags = record['f'][record['s']][FIELD_INDEX['flags']]
        assert oracle.cursor == [(0xf0 if flags & 0x8000000 else 0x28, 0x28)], '8007e894 arguments'

    # Quick-step test 800767c8.
    def step_ready(context):
        if chance(0.7):
            context['globals']['distance_xz'] = rnd(0, 0x200)
            context['me']['flags'] = context['me']['flags'] & ~0x1000000 | 0x40000
            context['other']['flags'] |= 0x40000
            if chance(0.7):
                context['me']['action'] = pick((0, 2))
    for number in range(count):
        case('step', STEP, lambda c: (RECORDS[c['subject']],), generator.randrange(2), step_ready)

    # Input 80076884.
    def pad(context):
        subject = context['subject']
        port = 1 if context['me']['flags'] & 0x8000000 else 0
        held = pressed = 0
        for bit in (0x04, 0x08, 0x10, 0x20, 0x40, 0x80, 0x100, 0x200, 0x800):
            held |= bit if chance(0.2) else 0
            pressed |= bit if chance(0.2) else 0
        directions = pick((0, 0, 0x1000, 0x2000, 0x4000, 0x8000, 0x3000, 0x6000, 0xc000, 0x9000, rnd(0, 15) << 12))
        held |= directions
        kind = pick((0x41, 0x41, 0x73, 0x53, 0x12, 0x23))
        analog = kind >> 4 in (5, 7)
        axes = [pick((0x80, 0x80, rnd(0, 255), rnd(0, 255), 0, 0xff, rnd(0x70, 0x90))) for _ in range(2)]
        for slot in range(2):
            poke(PAD_STATE + slot * 0x22, '2B', 0, kind if slot == port else pick((0x41, 0x73)))
            mine = slot == port
            poke(PAD_HELD[slot], 'H', held if mine else generator.getrandbits(16))
            poke(PAD_PRESSED[slot], 'H', pressed if mine else generator.getrandbits(16))
            poke(PAD_AXIS_X[slot], 'B', axes[0] if mine else rnd(0, 255))
            poke(PAD_AXIS_Y[slot], 'B', axes[1] if mine else rnd(0, 255))
        return [held, pressed, int(analog), axes[0], axes[1]]

    def input_ready(context):
        me = context['me']
        if chance(0.9):
            me['flags'] &= ~0x40
        if chance(0.5):
            step_ready(context)
        if chance(0.3):
            context['globals']['camera_side'] = me['flags'] >> 17 & 1
    for number in range(count * 2):
        case('input', INPUT, lambda c: (RECORDS[c['subject']],), generator.randrange(2), input_ready, extra=pad)

    # Heat 80073e2c.
    for number in range(count):
        cost, kind = pick((0x20, 0x480, 0x480, rnd(0, 0x1000), rnd(-0x100, 0x3000))), pick((1, 2, 2, 0, 3))
        case('heat', HEAT, lambda c: (RECORDS[c['subject']], cost, kind), generator.randrange(2), nothing, extra=lambda c: [cost, kind])

    # Timers 80077038.
    def timers_ready(context):
        me = context['me']
        if chance(0.85):
            me['locomotion'] = pick((0, 1, 2, 3, 4))
        if chance(0.3):
            me['hp'] = pick((0, rnd(0, 30)))
            me['damage_taken'] = rnd(0, 40)
            me['flags'] &= ~0x800000
            context['globals']['game_kind'] = pick((0, 0, 0, 1, 4, 6))
        if chance(0.3):
            me['hp'] = rnd(0, me['max_hp'] // 3)
            context['globals']['hp_floor'] = 1
        if chance(0.03):
            # A negative maximum reaches the rounding branch 800773bc of the HP floor.
            me['max_hp'], me['hp'], context['globals']['hp_floor'] = -rnd(1, 2000), -rnd(700, 3000), 1
            me['flags'] |= 0x8000000
    for number in range(count * 2):
        case('timers', TIMERS, lambda c: (RECORDS[c['subject']],), generator.randrange(2), timers_ready)

    # Hit reaction 80077770.
    def reaction_ready(context):
        me = context['me']
        me['pending_reaction'] = pick((rnd(1, 8), rnd(1, 8), rnd(1, 0x30)))
        if chance(0.6):
            me['down_timer'] = 0
        if chance(0.7):
            me['flags'] &= ~0x4
        if chance(0.3):
            me['velocity_y'] = rnd(-0xa0, -0x70)
    for number in range(count):
        case('reaction', REACTION, lambda c: (RECORDS[c['subject']],), generator.randrange(2), reaction_ready)

    # Commands 80077a9c.
    def commands_ready(context):
        me = context['me']
        if chance(0.9):
            me['locomotion'] = pick((0, 0, 1, 1, 2, 3, 4))
        if chance(0.12):
            reaction_ready(context)
        if chance(0.85):
            me['stagger'] = 0
        if chance(0.7):
            me['action'] = 0
        if chance(0.7):
            me['combo_lock'] = 0
        if chance(0.6):
            me['queue_count'] = rnd(1, 32)
            me['queue_write'] = (me['queue_read'] + me['queue_count']) & 0xff
            me[f'queue_{me["queue_read"] & 31}'] = rnd(1, 5)
        if chance(0.5):
            me['down_timer'] = 0
        if chance(0.4):
            me['flags'] |= 0x8000
            me['marks'] &= ~0x40
            me['stick_magnitude'] = 0x100
            me['locomotion'] = 1
            context['globals']['game_kind'] = pick((0, 0, 0, 4))
            if chance(0.4):
                me['heat'] = rnd(0xfe0, 0x1000)
                me['hp'] = pick((0, 1, rnd(0, 10)))
    for number in range(count * 3):
        case('commands', COMMANDS, lambda c: (RECORDS[c['subject']],), generator.randrange(2), commands_ready)

    # Velocity 80078194.
    def velocity_ready(context):
        me = context['me']
        if chance(0.85):
            me['locomotion'] = pick((0, 0, 1, 1, 2, 3, 4))
        if chance(0.5):
            me['position_y'] = me['ground_height']
            me['lunge_speed'] = pick((0x40, rnd(1, 0x200), rnd(-0x200, -1)))
    for number in range(count * 2):
        case('velocity', VELOCITY, lambda c: (RECORDS[c['subject']],), generator.randrange(2), velocity_ready)

    # Push point 80078704 and push 80078920.
    def close(context):
        first, second = context['fighters']
        if chance(0.85):
            context['globals']['distance_xz'] = rnd(0, 0x300)
        if chance(0.8):
            reach, turn = rnd(0, 0xa0), generator.random() * 2 * math.pi
            second['position_x'], second['position_z'] = first['position_x'] + round(math.cos(turn) * reach), first['position_z'] + round(math.sin(turn) * reach)
            second['position_y'] = first['position_y'] + pick((0, rnd(-0x80, 0x80), rnd(-0x400, 0x400)))
        for fighter in (first, second):
            spread = pick((0x20, 0x80, 0x100))
            fighter['previous_position_x'], fighter['previous_position_z'] = fighter['position_x'] + rnd(-spread, spread), fighter['position_z'] + rnd(-spread, spread)
            lean = pick((0, 0x40, 0x100, 0x200))
            fighter['body_bottom_x'], fighter['body_bottom_z'] = fighter['previous_position_x'] + rnd(-lean, lean), fighter['previous_position_z'] + rnd(-lean, lean)
            fighter['body_top_x'], fighter['body_top_z'] = fighter['previous_position_x'] + rnd(-lean, lean), fighter['previous_position_z'] + rnd(-lean, lean)
            fighter['body_bottom_y'] = fighter['position_y'] - 0x38
            fighter['body_top_y'] = fighter['body_bottom_y'] - pick((0x200, rnd(0x80, 0x300), rnd(-0x80, 0x80)))
            if chance(0.15):
                fighter['velocity_x'] = fighter['velocity_z'] = 0
        if chance(0.1):
            second['previous_position_x'], second['previous_position_z'] = first['previous_position_x'], first['previous_position_z']
        if chance(0.1):
            for fighter in (first, second):
                fighter['velocity_x'] = fighter['velocity_z'] = 0

    def line(context):
        first, second = context['fighters']
        if chance(0.6):
            start = [(first['previous_position_x'] + second['previous_position_x']) // 2, rnd(-2**31, 2**31 - 1), (first['previous_position_z'] + second['previous_position_z']) // 2]
            end = [first['previous_position_z'] - second['previous_position_z'] + start[0], rnd(-2**31, 2**31 - 1), second['previous_position_x'] - first['previous_position_x'] + start[2]]
        else:
            me = context['me']
            start = [me['position_x'] + rnd(-0x200, 0x200), 0, me['position_z'] + rnd(-0x200, 0x200)]
            end = [start[0] + rnd(-0x200, 0x200), 0, start[2] + rnd(-0x200, 0x200)]
        poke(ARGUMENTS, '3i', *start)
        poke(ARGUMENTS + 0x10, '3i', *end)
        poke(ARGUMENTS + 0x20, 'I', 0)
        return start + end

    for number in range(count):
        record, context = case('select', SELECT, lambda c: (ARGUMENTS, ARGUMENTS + 0x10, RECORDS[c['subject']], ARGUMENTS + 0x20), generator.randrange(2), close, extra=line)
        chosen = peek(ARGUMENTS + 0x20, 'I')[0] - RECORDS[record['s']]
        assert chosen in (0x92c, 0x93c)
        record['a'].append(int(chosen == 0x92c))
    for number in range(count * 2):
        case('push', PUSH_APART, lambda c: RECORDS, 0, close)

    # Ground 80078d20.
    def ground_ready(context):
        me = context['me']
        if chance(0.5):
            me['locomotion'] = pick((4, 4, 0, 1, 2))
        if chance(0.5):
            me['velocity_y'] = pick((rnd(0, 0x200), rnd(0x40, 0x100), 0x3f, 0x40))
            me['position_y'] = context['ground'](me) - rnd(0, 0x60)
    for number in range(count * 2):
        def shaped(context):
            context['ground'] = lambda me: ground_at(me['position_x'], me['position_z'])
            ground_ready(context)
        case('ground', GROUND, lambda c: (RECORDS[c['subject']],), generator.randrange(2), shaped)

    report = []
    for name, ranges in ROUTINES.items():
        total = sum((end - begin) // 4 for begin, end in ranges)
        inside = {address for address in coverage[name] if any(begin <= address < end for begin, end in ranges)}
        report.append(f'{name}={len(cases[name])}:{len(inside)}/{total}')
        if args.show_uncovered:
            missing = sorted(address for begin, end in ranges for address in range(begin, end, 4) if address not in inside)
            print(name, ' '.join(f'{address:x}' for address in missing), file=sys.stderr)
    args.export_cases.parent.mkdir(parents=True, exist_ok=True)
    args.export_cases.write_text(json.dumps(dict(
        octant=octant, digital_x=digital_x, digital_y=digital_y, combo_tree=combo_tree, terrains=terrains,
        rebalanced=base.rebalanced(overlay),
        schema=dict(fighter=[name for name, _, _ in FIELDS], globals=[name for name, _, _ in GLOBALS], gear=GEAR_FIELDS),
        routines=cases), separators=(',', ':')))
    events = sum(len(record['e']) // 5 for records in cases.values() for record in records)
    print('XENO_BATTLING_FIGHTER_RETAIL_EXPORT cases:executed/instructions ' + ' '.join(report) + f' presentation_events={events} modelled_record_bytes={len(modelled)}')


if __name__ == '__main__':
    main()
