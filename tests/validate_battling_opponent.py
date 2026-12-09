# SPDX-License-Identifier: AGPL-3.0-only
"""Export owned-retail cases of the Battling computer opponent.

Runs the retail opponent logic of the Battling program (disc file 35 at
8006faf0) in Unicorn on injected fighter records (player 1 at 8009872c,
player 2 at 80097010), opponent state blocks (80096f30, 80096f64) and
globals, and writes the cases that XenoDomainContracts replays through
runtime/battling/BattlingOpponent:

  step 80090e10 (states 8008fcc8, 8009031c, 80090990, 80090580 and every
  helper they call, the move application 8008ee1c and the quick-step
  request 800767c8), init 80090cc0, practice step 8008f280.

The harness and the kernel image are those of validate_battling_math.py;
kernel rand, ratan2 and the program's surface query 800828c4 run for real
over the loaded retail arena or a synthetic terrain.

Every case fills both records with random bytes and then the modelled
fields with plausible values; a later case may continue from the state a
previous case left (closed loop). The whole 2 MB of RAM is compared before
and after the call: a changed byte outside the stack must be a modelled
field, block word or global. Every data read is watched as well: it must
fall on a modelled field, a pointer the harness set, a block word, a
global or a listed table. Presentation entry points must not be reached.
Coverage is the share of each routine's instruction addresses executed.

Original tables, terrain cells and the exported cases stay local.
"""
import argparse
import json
import random
import struct
import sys
from pathlib import Path

from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_READ

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import validate_battling_math as base
from oracle.xenogears_disc import XenogearsDisc, unpack

PHYSICAL = base.PHYSICAL
RECORDS = (0x8009872c, 0x80097010)
BLOCKS = (0x80096f30, 0x80096f64)
# The record size is that of the analysis notes; the last bytes of player 1's span hold the globals 80099d98..
# 80099da2, which are therefore matched as globals first.
RECORD_SIZE, BLOCK_SIZE = 0x171c, 0x34
SEQUENCES = 0x800925a4
COMBO_TREE, DIGITAL_X, DIGITAL_Y = 0x80091178, 0x8005020c, 0x8005021c
GEAR_DATA = 0x80181000
STEP, INIT, PRACTICE = 0x80090e10, 0x80090cc0, 0x8008f280
PRESENTATION = (0x8008eb4c, 0x8008ebd0, 0x8008ed6c, 0x8007d190, 0x800776a8, 0x8007e894)
AI_BEGIN, AI_END = 0x8008ee1c, 0x80090f38
ROUTINES = {
    'move_apply': ((0x8008ee1c, 0x8008ef00),), 'practice': ((0x8008ef00, 0x8008f4f4),), 'helpers': ((0x8008f4f4, 0x8008fcc8),),
    'idle': ((0x8008fcc8, 0x8008fe80),), 'attacks': ((0x8008fe80, 0x8009031c),), 'close': ((0x8009031c, 0x80090504),),
    'advance': ((0x80090504, 0x80090894),), 'back_off': ((0x80090894, 0x80090c88),), 'init': ((0x80090c88, 0x80090e10),),
    'step': ((0x80090e10, 0x80090f38),), 'quick_step': ((0x800767c8, 0x80076884),)}


def _fields():
    fields = [('position_x', 0x00, 'i'), ('position_y', 0x04, 'i'), ('position_z', 0x08, 'i'), ('position_w', 0x0c, 'i'), ('stick_magnitude', 0x48, 'i'),
              ('move_direction', 0x58, 'i'), ('ramp_rise', 0x98, 'i'), ('ramp_fall', 0x9c, 'i'), ('hp', 0xb4, 'h'), ('heat', 0xb6, 'h'), ('max_hp', 0xbc, 'h'),
              ('shot_heat', 0xbe, 'h'), ('locomotion', 0xc4, 'B'), ('action', 0xc5, 'B'), ('control_angle_base', 0xcc, 'h'), ('control_angle', 0xce, 'h'),
              ('flags', 0xd0, 'I'), ('nearest_shot_distance', 0x8f4, 'i'), ('nearest_shot', 0x8f8, 'S'), ('hits_taken', 0x1668, 'h')]
    fields += [(f'queue_{index}', 0x9a0 + index, 'B') for index in range(32)]
    fields += [('queue_write', 0x9c0, 'B'), ('queue_read', 0x9c1, 'B'), ('queue_count', 0x9c2, 'B'), ('combo_state', 0x9c3, 'B')]
    fields += [(f'shot_mode_{slot}', 0x64c + slot * 0x44 + 0x33, 'B') for slot in range(8)]
    return fields


FIELDS = _fields()
BLOCK_FIELDS = [('fighter', 0x00, 'F'), ('timer', 0x04, 'h'), ('init_sixteen', 0x06, 'B'), ('init_ten', 0x07, 'B'), ('state', 0x08, 'B'), ('count', 0x09, 'B'),
                ('angle', 0x0a, 'h'), ('magnitude', 0x0c, 'h'), ('hold', 0x0e, 'B'), ('level', 0x0f, 'B'), ('weight_a', 0x10, 'i'), ('weight_b', 0x14, 'i'),
                ('weight_c', 0x18, 'i'), ('weight_d', 0x1c, 'i'), ('phase', 0x20, 'i'), ('gauge_limit', 0x24, 'i'), ('far_distance', 0x28, 'i'),
                ('flags', 0x2c, 'I'), ('hit_snap', 0x30, 'h')]
GLOBALS = [('distance_xz', 0x8009284c, 'i'), ('distance', 0x80092850, 'i'), ('bearing', 0x80092934, 'i'), ('hp_floor', 0x800928c4, 'B'),
           ('tether', 0x80092884, 'B'), ('seed', base.SEED, 'I'), ('level', 0x80099d98, 'B'), ('practice_behaviour', 0x80099da2, 'B'),
           ('shown_behaviour', 0x80092848, 'B'), ('second_computer', 0x80099d9e, 'B')]
SIZE = {'i': 4, 'I': 4, 'S': 4, 'F': 4, 'h': 2, 'B': 1}
# Record words the harness sets and the logic follows: combo table, opponent, block, rule record, class bits, move count.
POINTERS = {0x80: 4, 0xd8: 4, 0x15fc: 4, 0x1600: 4, 0x90a: 1, 0x911: 1}
GEAR_FIELDS = ['class_bits'] + [f'weight_{index}' for index in range(3)] + [f'damage_{state}' for state in range(15)] + [f'combo_class_{state}' for state in range(15)]


def special_count(gear):
    """The fighter setup's move count +0x911 (80084e3c..80084ea8)."""
    return sum(1 for move in range(14) if gear[f'damage_{move + 1}'] and gear[f'combo_class_{move}'])


class Oracle:
    def __init__(self, executable, overlay):
        self.retail = retail = base.Retail(executable, overlay)
        self.cpu = cpu = retail.cpu
        self.executed, self.faults, self.watching = set(), [], False
        self.field_bytes = {offset + step for _, offset, fmt in FIELDS for step in range(SIZE[fmt])}
        self.pointer_bytes = {offset + step for offset, size in POINTERS.items() for step in range(size)}
        self.block_bytes = {block + offset + step for block in BLOCKS for _, offset, fmt in BLOCK_FIELDS for step in range(SIZE[fmt])}
        self.global_bytes = {address + step for _, address, fmt in GLOBALS for step in range(SIZE[fmt])}
        self.tables = [(SEQUENCES, SEQUENCES + 42), (0x80070718, 0x80070748), (0x80070748, 0x80070780), (0x80070780, 0x800707a8),
                       (base.TERRAIN_POINTER, base.TERRAIN_POINTER + 4), (base.TERRAIN, base.TERRAIN + 0x10010), (GEAR_DATA, GEAR_DATA + 0x200),
                       (base.OCTANT_TABLE, base.OCTANT_TABLE + 2050)]
        cpu.hook_add(UC_HOOK_CODE, self._step, begin=0x80076000, end=AI_END)
        for address in PRESENTATION:
            cpu.hook_add(UC_HOOK_CODE, self._presentation, begin=address, end=address)
        cpu.hook_add(UC_HOOK_MEM_READ, self._read)

    def _step(self, cpu, address, size, user):
        self.executed.add(address)

    def _presentation(self, cpu, address, size, user):
        self.faults.append(f'presentation call {address:#x}')
        cpu.emu_stop()

    @staticmethod
    def _owner(pointer):
        for index, record in enumerate(RECORDS):
            if record <= pointer < record + RECORD_SIZE:
                return index, pointer - record
        return None, None

    @staticmethod
    def _listed(ranges, address, size):
        return any(begin <= address and address + size <= end for begin, end in ranges)

    def _written(self, before, after):
        if before == after:
            return
        for page in range(0, len(before), 0x1000):
            if before[page:page + 0x1000] == after[page:page + 0x1000]:
                continue
            for offset in range(page, page + 0x1000):
                if before[offset] == after[offset]:
                    continue
                address = offset | 0x80000000
                if base.STACK - 0x1000 <= address < base.STACK or address in self.global_bytes:
                    continue
                index, field = self._owner(address)
                if index is not None:
                    if field not in self.field_bytes and not 0x15fc <= field < 0x1600:
                        self.faults.append(f'write of unmodelled record byte +{field:#x}')
                elif address not in self.global_bytes and address not in self.block_bytes:
                    self.faults.append(f'write of unmodelled memory {address:#x}')

    def _read(self, cpu, access, address, size, value, user):
        if not self.watching:
            return
        address |= 0x80000000
        if base.STACK - 0x1000 <= address < base.STACK or all(address + step in self.global_bytes for step in range(size)):
            return
        index, offset = self._owner(address)
        if index is not None:
            if not all(offset + step in self.field_bytes or offset + step in self.pointer_bytes for step in range(size)):
                self.faults.append(f'read of unmodelled record byte +{offset:#x} ({size})')
        elif not all(address + step in self.global_bytes or address + step in self.block_bytes for step in range(size)) and not self._listed(self.tables, address, size):
            self.faults.append(f'read of unlisted memory {address:#x} ({size})')

    def run(self, entry, *arguments):
        self.faults = []
        before = bytes(self.cpu.mem_read(0, 0x200000))
        self.watching = True
        self.retail.call(entry, *arguments, count=200000)
        self.watching = False
        self._written(before, bytes(self.cpu.mem_read(0, 0x200000)))
        assert not self.faults, f'{entry:#x}: ' + '; '.join(sorted(set(self.faults)))
        assert self.retail.finished, f'{entry:#x} did not return'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('disc', type=Path)
    parser.add_argument('--export-cases', type=Path, required=True)
    parser.add_argument('--cases', type=int, default=6000, help='step cases per computer level')
    parser.add_argument('--show-uncovered', action='store_true')
    args = parser.parse_args()
    with XenogearsDisc(args.disc) as disc:
        executable, overlay, terrain_file = disc.executable(), unpack(disc.file(35)), unpack(disc.file(48))
    oracle = Oracle(executable, overlay)
    retail = oracle.retail
    poke, peek, cpu = retail.poke, retail.peek, retail.cpu
    generator = random.Random(0xc0b0)
    rnd, pick, chance = generator.randint, generator.choice, lambda share: generator.random() < share
    octant = retail.table(base.OCTANT_TABLE, 1025)
    load = retail.load
    digital_x, digital_y = list(executable[2048 + DIGITAL_X - load:][:16]), list(executable[2048 + DIGITAL_Y - load:][:16])
    combo_tree = peek(COMBO_TREE, '32B')
    sequences = peek(SEQUENCES, '42B')

    # The retail arena and a synthetic terrain where every fourth cell or so is surface class 1.
    real = list(struct.unpack_from('<16384I', terrain_file, 0))
    synthetic = [(rnd(-100, 20) & 0xffff) | generator.getrandbits(8) << 16 | pick((0, 1, 1, 2, 3)) << 24 | generator.getrandbits(4) << 28 for _ in range(0x4000)]
    terrains, images, loaded = [real, synthetic], {}, [None]

    def use_terrain(index):
        if loaded[0] == index:
            return
        if index not in images:
            poke(base.TERRAIN, '16384I', *terrains[index])
            poke(base.TERRAIN + 0x10000, '8I', *[0] * 8)
            poke(base.TERRAIN_POINTER, 'I', base.TERRAIN)
            retail.call(base.TERRAIN_LOAD, base.TERRAIN, 0, count=0x4000 * 16, until=base.TERRAIN_LOAD_END)
            assert retail.finished
            images[index] = bytes(cpu.mem_read(base.TERRAIN & PHYSICAL, 0x10020))
        cpu.mem_write(base.TERRAIN & PHYSICAL, images[index])
        loaded[0] = index

    def random_gear():
        gear = dict(class_bits=rnd(0, 7))
        for index in range(3):
            gear[f'weight_{index}'] = pick((0x80, 0x80, 0, 0xff, rnd(0, 255)))
        for state in range(15):
            gear[f'damage_{state}'] = pick((0, 10, 20, 25, rnd(0, 255)))
            gear[f'combo_class_{state}'] = pick((0, 0, 1, rnd(0, 255)))
        if chance(0.1):
            for state in range(15):
                gear[f'damage_{state}'] = 0
        return gear

    def write_gear(index, gear):
        address = GEAR_DATA + index * 0x100
        cpu.mem_write(address & PHYSICAL, generator.randbytes(0x100))
        # Byte 9 is the fourth weight and the damage of combo state 0 at once.
        poke(address + 6, '3B', *[gear[f'weight_{index}'] for index in range(3)])
        poke(address + 9, '15B', *[gear[f'damage_{state}'] for state in range(15)])
        for state in range(15):
            poke(address + 0x80 + state * 4 + 3, 'B', gear[f'combo_class_{state}'])

    def angle():
        return pick((rnd(-0x800, 0x800), rnd(-0x8000, 0x7fff), pick((0, 0x400, 0x800, -0x400, 0xc00))))

    def random_fighter(index, computer):
        x, z = pick((rnd(0x200, 0x7c00), rnd(0x3e00, 0x4100), 0x3f80)), pick((rnd(0x200, 0x7c00), rnd(0x3e00, 0x4100), 0x3f80))
        max_hp = pick((300, 300, rnd(1, 2000)))
        f = dict(position_x=x, position_y=rnd(-0x800, 0), position_z=z, position_w=rnd(-2**31, 2**31 - 1),
                 stick_magnitude=pick((0, 0x100, 0xff, rnd(0, 0x100), rnd(-0x40, 0x140))), move_direction=pick((0, 0x800, angle())),
                 ramp_rise=pick((0x10, 0x10, rnd(-0x40, 0x100))), ramp_fall=pick((0x10, 0x10, rnd(-0x40, 0x100))), max_hp=max_hp,
                 hp=pick((max_hp, rnd(0, max_hp), rnd(0, max_hp // 3 + 1), 1)), heat=pick((0, rnd(0, 0x1000), rnd(0xa00, 0xc00), rnd(0xb80, 0xb80 + 0x400))),
                 shot_heat=pick((0x480, 0x480, rnd(0, 0x1000))), locomotion=pick((0, 0, 1, 2, 4, 5, rnd(0, 7))), action=pick((0, 0, 2, 2, 4, rnd(0, 5))),
                 control_angle_base=pick((0x400, -0x400, rnd(-0x800, 0x800))), control_angle=pick((0, 0x400, rnd(-0x800, 0x800))),
                 nearest_shot_distance=pick((0x10000, 0x10000, rnd(0, 0x600), rnd(0x1f0, 0x610), rnd(0x3f0, 0x510), rnd(0x700, 0x1100), rnd(0, 0x8000))),
                 nearest_shot=rnd(0, 7), hits_taken=pick((0, rnd(0, 40), rnd(-3, 3))))
        flags = 0
        for bit, share in ((0x2, .3), (0x38, .2), (0x100, .3), (0x8000, .3), (0x40000, .7), (0x1000000, .3), (0x80000000, .1)):
            if chance(share):
                flags |= bit
        flags |= rnd(0, 3) << 29 | generator.getrandbits(32) & 0x06f6f6c1 * chance(0.2)
        if computer:
            flags |= 0x40
        elif chance(0.5):
            flags |= 0x40
        if index == 1:
            flags |= 0x8000000
        f['flags'] = flags
        commands = pick(((1, 2, 3, 4, 5), (0, 1, 2, 3, 4, 5, 6, 7)))
        for slot in range(32):
            f[f'queue_{slot}'] = pick(commands)
        count, read = pick((0, 0, 1, 2, rnd(0, 32), 30, 31, 32)), rnd(0, 255)
        f.update(queue_read=read, queue_count=count, queue_write=(read + count) & 0xff, combo_state=rnd(0, 14))
        for slot in range(8):
            f[f'shot_mode_{slot}'] = pick((0, 1, 1, 2, 3, rnd(0, 255)))
        assert [name for name, _, _ in FIELDS] == list(f) or set(f) == {name for name, _, _ in FIELDS}
        return f

    def random_block(index, level):
        return dict(fighter=index, timer=pick((0, 1, -1, 2, rnd(-5, 200), rnd(-0x8000, 0x7fff))), init_sixteen=pick((0x10, rnd(0, 255))), init_ten=pick((0xa, rnd(0, 255))),
                    state=pick((0, 1, 2, 3, 0, 1, 2, 3, rnd(0, 255))), count=pick((0, 0, 1, 2, rnd(0, 8), rnd(0, 255))), angle=angle(),
                    magnitude=pick((0, 0xff, 0, rnd(-0x8000, 0x7fff))), hold=pick((0, 1, rnd(0, 255))), level=rnd(0, 255),
                    weight_a=pick((0x80, 0x80, rnd(0, 255), rnd(0, 24))), weight_b=pick((0x80, 0x80, rnd(0, 255), rnd(0, 24))), weight_c=pick((0x80, 0x80, rnd(0, 255))),
                    weight_d=pick((0x80, 0x80, rnd(0, 255), rnd(0, 24))), phase=pick((0, 0, 1, 1, 2, rnd(-5, 5))),
                    gauge_limit=pick((0xb80, 0xb80, rnd(0, 0x1000))), far_distance=pick((rnd(0x100, 0x700), rnd(0, 0x2000))),
                    flags=generator.getrandbits(32) if chance(0.3) else generator.getrandbits(16), hit_snap=pick((0, rnd(0, 40), rnd(-3, 45))))

    def random_globals(first, second, level):
        dx, dz = first['position_x'] - second['position_x'], first['position_z'] - second['position_z']
        flat = int((dx * dx + dz * dz) ** 0.5)
        thresholds = (0x100, 0x180, 0x200, 0x300, 0x600, 0x800, 0x1000)
        return dict(distance_xz=pick((flat, rnd(0, 0x400), rnd(0, 0x1200), pick(thresholds) + rnd(-2, 2))), distance=pick((flat, rnd(0, 0x800), 0x4b0 + rnd(-2, 2))),
                    bearing=angle(), hp_floor=pick((0, 0, 1)), tether=pick((0, 0, 0, 1)), seed=generator.getrandbits(32), level=level,
                    practice_behaviour=pick((rnd(0, 13), rnd(0, 13), rnd(0, 255))), shown_behaviour=rnd(0, 15), second_computer=rnd(0, 1))

    def write_values(address, layout, values):
        for name, offset, fmt in layout:
            value = values[name]
            if fmt == 'S':
                poke(address + offset, 'I', address + 0x64c + value * 0x44)
            elif fmt == 'F':
                poke(address + offset, 'I', RECORDS[value])
            else:
                poke(address + offset, fmt, value & 0xffffffff if fmt == 'I' else base.s32(value) if fmt == 'i' else value)

    def read_values(address, layout):
        values = []
        for name, offset, fmt in layout:
            value = peek(address + offset, 'I' if fmt in 'SF' else fmt)[0]
            if fmt == 'S':
                slot = value - address - 0x64c
                assert slot % 0x44 == 0 and 0 <= slot < 8 * 0x44
                value = slot // 0x44
            elif fmt == 'F':
                assert value in RECORDS, f'block fighter {value:#x}'
                value = RECORDS.index(value)
            values.append(value)
        return values

    def block_of(fighter):
        # 80090cd0: the block is chosen by the player-two flag.
        return 1 if fighter['flags'] & 0x8000000 else 0

    def write_all(gears, fighters, blocks, values):
        for slot in range(2):
            write_gear(slot, gears[slot])
            record = RECORDS[slot]
            cpu.mem_write(record & PHYSICAL, generator.randbytes(RECORD_SIZE))
            write_values(record, FIELDS, fighters[slot])
            poke(record + 0x80, 'I', GEAR_DATA + slot * 0x100 + 0x80)
            poke(record + 0xd8, 'I', RECORDS[1 - slot])
            poke(record + 0x15fc, 'I', BLOCKS[block_of(fighters[slot])])
            poke(record + 0x1600, 'I', GEAR_DATA + slot * 0x100)
            poke(record + 0x90a, 'B', gears[slot]['class_bits'])
            poke(record + 0x911, 'B', special_count(gears[slot]))
        for slot in range(2):
            cpu.mem_write(BLOCKS[block_of(fighters[slot])] & PHYSICAL, generator.randbytes(BLOCK_SIZE))
            write_values(BLOCKS[block_of(fighters[slot])], BLOCK_FIELDS, blocks[slot] | dict(fighter=slot))
        for name, address, fmt in GLOBALS:
            poke(address, fmt, values[name])

    current = [None, None]

    def snapshot():
        return ([read_values(RECORDS[slot], FIELDS) for slot in range(2)], [read_values(BLOCKS[block_of(current[slot])], BLOCK_FIELDS) for slot in range(2)],
                [peek(address, fmt)[0] for _, address, fmt in GLOBALS])

    def changes(before, after):
        return [item for index, (old, new) in enumerate(zip(before, after)) if old != new for item in (index, new)]

    names = [name for name, _, _ in FIELDS]
    block_names = [name for name, _, _ in BLOCK_FIELDS]
    global_names = [name for name, _, _ in GLOBALS]
    cases = dict(step=[], init=[], practice=[])
    previous = [None]

    def case(routine, entry, level):
        subject = generator.randrange(2)
        terrain = generator.randrange(2)
        use_terrain(terrain)
        gears = [random_gear(), random_gear()]
        fighters = [random_fighter(slot, slot == subject) for slot in range(2)]
        blocks = [random_block(slot, level) for slot in range(2)]
        values = random_globals(fighters[0], fighters[1], level)
        if routine == 'practice':
            subject = 1
            fighters[1]['flags'] |= 0x8000000
            if chance(0.5):
                values['shown_behaviour'] = values['practice_behaviour']
            if chance(0.4):
                blocks[1]['timer'] = pick((0, 0, 1, rnd(0, 3)))
        if routine == 'step' and previous[0] is not None and chance(0.6):
            # Continue from the block and intent the previous case left.
            last_subject, last_fighter, last_block = previous[0]
            blocks[subject] = dict(zip(block_names, last_block)) | dict(fighter=subject)
            for name in ('stick_magnitude', 'move_direction', 'control_angle'):
                fighters[subject][name] = last_fighter[names.index(name)]
            for name in [f'queue_{slot}' for slot in range(32)] + ['queue_write', 'queue_read', 'queue_count', 'combo_state']:
                fighters[subject][name] = last_fighter[names.index(name)]
            fighters[subject]['flags'] = fighters[subject]['flags'] & ~0x8002 | 0x40
        if routine == 'step' and chance(0.15):
            # Zone tests of the scripted bout: fighters beyond the centre or on class 1, player 2 driven.
            values['hp_floor'] = 1
            subject = 1
            fighters[1]['flags'] |= 0x8000040
            for fighter in fighters:
                if chance(0.5):
                    fighter['position_x'], fighter['position_z'] = rnd(0x3f80, 0x4400), rnd(0x3f80, 0x4400)
        for slot in range(2):
            if fighters[slot]['nearest_shot_distance'] < 0x10000 and chance(0.5):
                fighters[slot][f'shot_mode_{fighters[slot]["nearest_shot"]}'] = 1
        if routine != 'practice' and not values['hp_floor'] and chance(0.05):
            # The swapped assignment: the player-two flag on player 1's record and not on player 2's.
            fighters[0]['flags'] |= 0x8000000
            fighters[1]['flags'] &= ~0x8000000
        current[:] = fighters
        write_all(gears, fighters, blocks, values)
        before = snapshot()
        oracle.executed = set()
        oracle.run(entry, RECORDS[subject])
        covered.update(oracle.executed)
        for slot in range(2):
            assert peek(RECORDS[slot] + 0x15fc, 'I')[0] == BLOCKS[block_of(fighters[slot])], 'block pointer'
        after = snapshot()
        record = dict(s=subject, t=terrain, g=[[gear[name] for name in GEAR_FIELDS] for gear in gears], f=before[0], b=before[1], m=before[2],
                      d=[changes(before[0][0], after[0][0]), changes(before[0][1], after[0][1]), changes(before[1][0], after[1][0]),
                         changes(before[1][1], after[1][1]), changes(before[2], after[2])])
        cases[routine].append(record)
        if routine == 'step':
            previous[0] = (subject, after[0][subject], after[1][subject])

    covered = set()
    for level in (0, 1, 2):
        for number in range(args.cases):
            case('step', STEP, level if not chance(0.02) else rnd(3, 255))
        for number in range(args.cases // 6):
            case('init', INIT, level)
        for number in range(args.cases // 3):
            case('practice', PRACTICE, level)

    report = []
    for name, ranges in ROUTINES.items():
        total = sum((end - begin) // 4 for begin, end in ranges)
        inside = {address for address in covered if any(begin <= address < end for begin, end in ranges)}
        report.append(f'{name}={len(inside)}/{total}')
        if args.show_uncovered:
            missing = sorted(address for begin, end in ranges for address in range(begin, end, 4) if address not in inside)
            print(name, ' '.join(f'{address:x}' for address in missing), file=sys.stderr)
    args.export_cases.parent.mkdir(parents=True, exist_ok=True)
    args.export_cases.write_text(json.dumps(dict(
        octant=octant, digital_x=digital_x, digital_y=digital_y, combo_tree=combo_tree, sequences=sequences, terrains=terrains,
        rebalanced=base.rebalanced(overlay),
        schema=dict(fighter=names, block=block_names, globals=global_names, gear=GEAR_FIELDS), routines=cases), separators=(',', ':')))
    print('XENO_BATTLING_OPPONENT_RETAIL_EXPORT ' + ' '.join(f'{name}={len(records)}' for name, records in cases.items()) +
          ' levels=0,1,2 coverage executed/instructions ' + ' '.join(report))


if __name__ == '__main__':
    main()
