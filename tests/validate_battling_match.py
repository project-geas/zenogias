# SPDX-License-Identifier: AGPL-3.0-only
"""Lockstep oracle of the Battling fight update on the owned disc.

The Battling program (disc file 35 at 8006faf0) runs in Unicorn beside the
kernel executable, with every COP2 instruction of both carried out by the
modelled geometry coprocessor of validate_battling_math.py. Two real Gears
are set up the way the fighter setup 80084c88 leaves them for the routines
of the fight: the Gear file is placed in RAM and relocated by the program's
own 8008af6c; the model hierarchy is a node tree linked by the program's
80089c88, with one node per bone (type 1 for a bone with a model block, its
payload pointing at the block's vertices in the file) and the 48 motion
records built by the program's own 8008b13c. The round starts with the real
80079b44 and the caller's start positions (80085b10).

Every frame then runs what the main loop runs in program state 1: the frame
counter (80088f4c), the fight update 80079df0, the fight camera 800796b8 and
the draw's hierarchy traversal 8008a7e0 of both models. Pads are scripted
for both players and handed to the update through the kernel's pad queue
(two samples a frame, as two vertical blanks queue them). The modelled state
(both records' fields, their volumes, projectiles, node words, matrices,
hidden flags and motion counters, and the match globals) is read at the end
of every stage of 80079df0 and after the camera and traversal; the cases
store the state at the start of each frame and the changes after each stage,
and XenoDomainContracts replays every stage through runtime/battling from
the retail state at the start of that frame.

Presentation is stubbed at its entry (sound 8008eb4c / 8008ebd0 / 8008ed6c /
8008eb88, effects 8007d190 / 80073f34 / 8007c100 / 8007cd44 / 8007c880 /
8007d65c / 8007d7a8 / 8007dc74 / 8007e31c / 8007bacc, text, rumble, the
effect and HUD resets of the round init). The two generator draws of the
projectile trail colours (call sites 8007398c, 80073a24) are served from a
separate stream, as the port keeps cosmetic draws apart. Every other kernel
routine runs for real. Every write outside the modelled state and the
emulator's scratch is a failure unless it is on the list of words nothing
reads (with the reason).

Original data and the exported cases stay local.
"""
import argparse
import json
import random
import struct
import sys
from pathlib import Path

from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE, UC_HOOK_MEM_READ
from unicorn.mips_const import UC_MIPS_REG_0, UC_MIPS_REG_A0, UC_MIPS_REG_A1, UC_MIPS_REG_A2, UC_MIPS_REG_PC, UC_MIPS_REG_RA, UC_MIPS_REG_S2, UC_MIPS_REG_SP, UC_MIPS_REG_V0

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import validate_battling_math as base
import validate_battling_fighter as fighter_oracle
from oracle.battling import (DATA_DIRECTORY, GEAR_COUNT, RULES_FILE_ID, battling_file, gear_class_bits, gear_container,
                                            gear_model_file)
from oracle.xenogears_disc import XenogearsDisc, unpack

PHYSICAL = base.PHYSICAL
RECORDS = fighter_oracle.RECORDS
RECORD_SIZE = 0x171c
GEAR_FILES = (0x800a0000, 0x800e0000)
RULES = 0x80120000
MODELS = (0x80130000, 0x80138000)
HEAP_CURSOR, HEAP = 0x80160000, 0x80160010
MAIN_OBJECT = HEAP + 0x5f000
REST_ENTRY = 0x8009264c
READOUTS = 0x80096fb8
CAMERA_EYE, CAMERA_REFERENCE = 0x8009871c, 0x8009867c
FRAME, ROUND_INIT, CAMERA, TRAVERSE, BUILD, RELOCATE, ATTACH = 0x80079df0, 0x80079b44, 0x800796b8, 0x8008a7e0, 0x8008b13c, 0x8008af6c, 0x80089c88
RAND = base.RAND
COSMETIC_RAND = (0x80073994, 0x80073a2c)
PAD_HELD, PAD_PRESSED = (0x80059570, 0x80059574), (0x8005948c, 0x80059490)
STUBS = {
    # Presentation: sounds, effects, text, rumble.
    0x8008eb4c: 0, 0x8008ebd0: 0, 0x8008ed6c: 0, 0x8008eb88: 0, 0x8007d190: 0, 0x80073f34: 0, 0x8007c100: 0, 0x8007cd44: 0, 0x8007c880: 0,
    0x8007d65c: 0, 0x8007d7a8: 0, 0x8007dc74: 0, 0x8007e31c: 0, 0x8007bacc: 0, 0x800776a8: 0, 0x8007e894: 0, 0x8007ec54: 0, 0x8003fbf8: 0,
    0x8003708c: 0, 0x8007e528: 0, 0x80019964: 0, 0x80088bd4: 0, 0x80031bdc: 0,
    # Round init helpers without rule state: HUD 8008d580, text 8007e24c, effects 8007bb7c, lights 8008dca8, replay 8007f834,
    # sound 8008e620, event 800720c4, kernel 800346a4, shadow primitives 80087ab0, +0x15d8 block 80078ed4.
    0x8008d580: 0, 0x8007e24c: 0, 0x8007bb7c: 0, 0x8008dca8: 0, 0x8007f834: 0, 0x8008e620: 0, 0x800720c4: 0, 0x800346a4: 0, 0x80087ab0: 0,
    0x80078ed4: 0,
    # Pad: no reset pending (80036410), the pad of each port is a connected digital pad (80035734), the queue flush 80036420.
    0x80036410: 0, 0x80035734: 1, 0x80036420: 0,
    # Texture uploads of the relocation (8008a040), the heap tag.
    0x8008a040: 0, 0x800324b8: 0,
}
FORBIDDEN = {0x80080c48: 'pause menu', 0x800720d4: 'scripted event', 0x8008f280: 'practice dummy'}
STAGE_HOOKS = [(0x80079ec8, 'projectiles_first'), (0x80079ed0, 'projectiles_second'), (0x80079ee8, 'reset'), (0x80079ef0, 'hits_first'),
               (0x80079ef8, 'hits_second'), (0x8007a068, 'input'), (0x8007a0cc, 'opponents'), (0x8007a0f8, 'pending'), (0x8007a104, 'round'),
               (0x8007a10c, 'timers_first'), (0x8007a114, 'timers_second'), (0x8007a128, 'commands_first'), (0x8007a13c, 'commands_second'),
               (0x8007a150, 'velocity_first'), (0x8007a158, 'velocity_second'), (0x8007a160, 'ground_second'), (0x8007a168, 'ground_first'),
               (0x8007a174, 'push'), (0x8007a184, 'model'), (0x8007a194, 'animation_first'), (0x8007a19c, 'animation_second'),
               (0x8007a1ac, 'replay'), (0x8007a1b4, 'body_first'), (0x8007a1bc, 'body_second'), (0x8007a1cc, 'events_first'), (0x8007a204, 'events_second')]
NODE = 0xa0
# The computer opponent's blocks (fighter +0x15fc): 80090cc0 resets them in every round reset; validate_battling_opponent.py
# checks that routine and the steps against the port.
OPPONENT_BLOCKS = (0x80096f30, 0x80096f64)
OPPONENT_BLOCK_FIELDS = [('timer', 0x04, 'h'), ('init_sixteen', 0x06, 'B'), ('init_ten', 0x07, 'B'), ('state', 0x08, 'B'), ('count', 0x09, 'B'),
                         ('angle', 0x0a, 'h'), ('magnitude', 0x0c, 'h'), ('hold', 0x0e, 'B'), ('level', 0x0f, 'B'), ('weight_a', 0x10, 'i'), ('weight_b', 0x14, 'i'),
                         ('weight_c', 0x18, 'i'), ('weight_d', 0x1c, 'i'), ('phase', 0x20, 'i'), ('gauge_limit', 0x24, 'i'), ('far_distance', 0x28, 'i'),
                         ('flags', 0x2c, 'I'), ('hit_snap', 0x30, 'h')]


def s16(value):
    return (value & 0xffff) - ((value & 0x8000) << 1)


class Gte(base.Gte):
    """validate_battling_math's coprocessor plus the translation registers (control 5..7, MVMVA with TR) and GPL,
    which the point reader 80073b7c and the kernel blend 8004901c use."""

    def __init__(self):
        super().__init__()
        self.translation = [0, 0, 0]

    def write_control(self, register, value):
        if 5 <= register <= 7:
            self.translation[register - 5] = s32(value)
        else:
            super().write_control(register, value)

    def read_control(self, register):
        if 5 <= register <= 7:
            return self.translation[register - 5] & 0xffffffff
        return super().read_control(register)

    def command(self, word):
        shift, matrix, vector, translation, positive, function = 12 * (word >> 19 & 1), word >> 17 & 3, word >> 15 & 3, word >> 13 & 3, bool(word >> 10 & 1), word & 0x3f
        if function == 0x12 and translation == 0:
            if matrix != 0 or vector not in (0, 3):
                raise NotImplementedError(f'MVMVA variant {word:#x}')
            source = self.vector if vector == 0 else self.ir[1:]
            for row in range(3):
                total = self.translation[row] << 12
                for column in range(3):
                    total += self.rotation[row * 3 + column] * source[column]
                    total = ((total + (1 << 43)) & ((1 << 44) - 1)) - (1 << 43)
                self._store(row + 1, total, shift, positive)
        elif function == 0x3e:  # GPL: MAC = (MAC << shift) + IR0 * IR
            ir = self.ir
            for index in (1, 2, 3):
                self._store(index, (self.mac[index] << shift) + ir[index] * ir[0], shift, positive)
        else:
            super().command(word)


class Machine:
    def __init__(self, executable, overlay, rules, terrain_file):
        base.GTE_RANGES = ()
        self.retail = retail = base.Retail(executable, overlay)
        retail.gte = Gte()
        self.cpu = cpu = retail.cpu
        load, size = struct.unpack_from('<II', executable, 24)
        for begin, end in ((load, load + size), (base.OVERLAY, base.OVERLAY + len(overlay))):
            for address in range(begin, end, 4):
                word = retail.word(address)
                if word >> 26 not in (0x12, 0x32, 0x3a) or word >> 26 == 0x12 and not word & 1 << 25 and word >> 21 & 31 not in (0, 2, 4, 6):
                    continue
                before = retail.word(address - 4)
                if before >> 26 in (1, 2, 3, 4, 5, 6, 7, 0x14, 0x15, 0x16, 0x17) or before >> 26 == 0 and before & 0x3f in (8, 9):
                    continue    # COP2 in a delay slot: only the drawing code has them; reaching one faults below.
                retail.words[address] = word
                cpu.hook_add(UC_HOOK_CODE, retail._coprocessor, begin=address, end=address)
        self.cosmetic = random.Random(1)
        self.samples, self.stage_states, self.stubbed, self.stale = [], [], [], []
        self.capture = None
        for address in STUBS:
            cpu.hook_add(UC_HOOK_CODE, self._stub, begin=address, end=address)
        self.allowed = set()
        for address in FORBIDDEN:
            cpu.hook_add(UC_HOOK_CODE, self._forbidden, begin=address, end=address)
        # The event sequence 80072170 past its 8009293c test: the script machine runs from here (not modelled); the bout ends.
        self.event_stopped = False
        cpu.hook_add(UC_HOOK_CODE, self._event_sequence, begin=0x8007219c, end=0x8007219c)
        cpu.hook_add(UC_HOOK_CODE, self._queue, begin=0x80035cdc, end=0x80035cdc)
        cpu.hook_add(UC_HOOK_CODE, self._rand, begin=RAND, end=RAND)
        cpu.hook_add(UC_HOOK_CODE, self._program_state, begin=0x80083c0c, end=0x80083c0c)
        cpu.hook_add(UC_HOOK_CODE, self._wall, begin=base.WALL, end=base.WALL)
        for address, name in STAGE_HOOKS:
            cpu.hook_add(UC_HOOK_CODE, self._stage, begin=address, end=address, user_data=name)
        self.poke, self.peek = retail.poke, retail.peek
        self.poke(RULES, f'{len(rules)}s', rules)
        count, first, second, end = struct.unpack_from('<4I', rules, 0)
        self.poke(0x80092874, 'I', RULES + second)
        cells = list(struct.unpack_from('<16384I', terrain_file, 0))
        self.poke(base.TERRAIN, f'{len(cells)}I', *cells)
        self.poke(base.TERRAIN + 0x10000, '8I', *[0] * 8)
        self.poke(base.TERRAIN_POINTER, 'I', base.TERRAIN)
        retail.call(base.TERRAIN_LOAD, base.TERRAIN, 0, count=0x4000 * 16, until=base.TERRAIN_LOAD_END)
        assert retail.finished
        self.class_bits = None

    def _return(self, value):
        self.cpu.reg_write(UC_MIPS_REG_V0, value & 0xffffffff)
        self.cpu.reg_write(UC_MIPS_REG_PC, self.cpu.reg_read(UC_MIPS_REG_RA))

    def _stub(self, cpu, address, size, user):
        if address == 0x80031bdc and cpu.reg_read(UC_MIPS_REG_A1) == 1 and False:
            pass
        self.stubbed.append(address)
        self._return(STUBS[address])

    def _event_sequence(self, cpu, address, size, user):
        self.event_stopped = True
        cpu.emu_stop()

    def _forbidden(self, cpu, address, size, user):
        if address in self.allowed:
            return
        raise AssertionError(f'reached {FORBIDDEN[address]} ({address:#x})')

    def _queue(self, cpu, address, size, user):
        if not self.samples:
            self._return(0)
            return
        (held0, pressed0), (held1, pressed1) = self.samples.pop(0)
        self.poke(PAD_HELD[0], 'H', held0)
        self.poke(PAD_HELD[1], 'H', held1)
        self.poke(PAD_PRESSED[0], 'H', pressed0)
        self.poke(PAD_PRESSED[1], 'H', pressed1)
        self._return(1)

    def _rand(self, cpu, address, size, user):
        if cpu.reg_read(UC_MIPS_REG_RA) in COSMETIC_RAND:
            self._return(self.cosmetic.randrange(0x8000))

    def _program_state(self, cpu, address, size, user):
        self.poke(0x80092794, 'I', cpu.reg_read(UC_MIPS_REG_A0))
        self._return(0)

    def _wall(self, cpu, address, size, user):
        # The word 800828f8 reads at sp + 0x14 of its own frame (sp - 0xa0) without writing it.
        sp = cpu.reg_read(UC_MIPS_REG_SP)
        self.stale.append((cpu.reg_read(UC_MIPS_REG_RA), s32(self.peek(sp - 0xa0 + 0x14, 'I')[0])))

    def _stage(self, cpu, address, size, name):
        if self.capture is not None:
            self.capture(name)

    def call(self, entry, *arguments, count=20_000_000):
        self.retail.call(entry, *arguments, count=count)
        assert self.retail.finished or self.event_stopped, f'{entry:#x} did not return (pc {self.cpu.reg_read(UC_MIPS_REG_PC):#x})'

    # ------------------------------------------------------------ setup

    def malloc_code(self):
        # 80031bdc stays stubbed for the program's own calls; the motion builder's allocations use this bump
        # allocator, installed for the duration of the build.
        pass

    def gear(self, player, gear, data, class_bits):
        record, file, model = RECORDS[player], GEAR_FILES[player], MODELS[player]
        container = gear_container(data)
        bones = container['bones']
        self.poke(file, f'{len(data)}s', data)
        self.call(RELOCATE, file)
        word = lambda offset: self.peek(file + offset, 'I')[0]
        parameters, animations, combos = word(0x10), word(0x14), word(0x18)
        # Model hierarchy: scene node, root node (type 2), payload, bone pointers, nodes, fake model blocks, records.
        scene, root = model, model + NODE
        payload, pointers, records, blocks = model + 2 * NODE, model + 2 * NODE + 0x40, model + 0x400, model + 0x800
        nodes = model + 0x2000
        assert nodes + NODE * len(bones) <= model + 0x8000 and blocks + 0x40 * len(bones) <= nodes
        self.cpu.mem_write(model & PHYSICAL, bytes(0x8000))
        self.poke(scene + 0xc, '9h', 0x1000, 0, 0, 0, 0x1000, 0, 0, 0, 0x1000)
        self.poke(root, '2I', 2, payload)
        self.poke(root + 0x8c, 'I', scene)
        self.poke(payload, 'h', len(bones))
        self.poke(payload + 4, '2I', pointers, records)
        self.poke(pointers, f'{len(bones)}I', *[nodes + NODE * index for index in range(len(bones))])
        pack = container['model_pack']
        for index, bone in enumerate(bones):
            node = nodes + NODE * index
            node_payload = blocks + index * 0x40
            if bone['model_block'] >= 0:
                header = pack + 0x10 + bone['model_block'] * 0x38
                vertices = file + pack + struct.unpack_from('<I', data, header + 8)[0]
                self.poke(node, '2I', 1, node_payload)
                # Payload word 0 holds the hidden bit; +0x14 points at a block whose +8 is the vertex array.
                self.poke(node_payload + 0x14, 'I', node_payload + 0x20)
                self.poke(node_payload + 0x20 + 8, 'I', vertices)
            else:
                self.poke(node, '2I', 0, node_payload)
            self.poke(node + 0x2c, '3h', *bone['translation'])
            self.poke(node + 0x44, '3h', *bone['rotation'])
            self.call(ATTACH, root if bone['parent'] < 0 else nodes + NODE * bone['parent'], node)
        self.poke(HEAP_CURSOR, 'I', HEAP if player == 0 else HEAP + 0x30000)
        motions = word(8)
        builder_malloc = self.cpu.hook_add(UC_HOOK_CODE, self._malloc, begin=0x80031bdc, end=0x80031bdc)
        try:
            for slot in range(48):
                self.call(BUILD, self.peek(motions + 4 + slot * 4, 'I')[0], records + slot * 0x14, root)
        finally:
            self.cpu.hook_del(builder_malloc)
        # The record fields 80084c88 sets (80084cb0..80084e44).
        self.cpu.mem_write(record & PHYSICAL, bytes(RECORD_SIZE))
        rule = RULES + struct.unpack_from('<4I', self.rules_header, 0)[2] + gear * 0x20
        flags = 0x8000000 if player else 0
        self.poke(record + 0xd0, 'I', flags)
        self.poke(record + 0xd8, 'I', RECORDS[1 - player])
        self.poke(record + 0x5c, 'I', root)
        self.poke(record + 0x1600, 'I', rule)
        self.poke(record + 0x909, '2B', gear, class_bits)
        self.poke(record + 0x8fc, 'I', parameters)
        self.poke(record + 0x7c, 'I', animations)
        self.poke(record + 0x900, 'I', parameters + 0x34)
        self.poke(record + 0x80, 'I', combos)
        self.poke(record + 0x904, 'I', parameters + self.peek(parameters + 0x30, 'I')[0])
        self.poke(record + 0x908, 'B', self.peek(parameters + 0xe, 'B')[0])
        self.poke(record + 0x15d4, '3B', *self.peek(parameters + 0x10, '3B'))
        self.poke(record + 0xcc, 'h', 0)
        self.poke(record + 0x15fc, 'I', OPPONENT_BLOCKS[player])
        # 80084e3c..80084ea8: the move counts +0x911 (moves with damage and a combo class) and +0x912 (damage, no class).
        damage, classes = self.peek(rule + 0xa, '14B'), [self.peek(combos + move * 4 + 3, 'B')[0] for move in range(14)]
        self.poke(record + 0x911, '2B', sum(1 for move in range(14) if damage[move] and classes[move]), sum(1 for move in range(14) if damage[move] and not classes[move]))
        return dict(root=root, payload=payload, pointers=pointers, records=records, nodes=nodes, blocks=blocks, bones=len(bones), combos=combos)

    def _malloc(self, cpu, address, size, user):
        n = cpu.reg_read(UC_MIPS_REG_A0)
        pointer = self.peek(HEAP_CURSOR, 'I')[0]
        self.poke(HEAP_CURSOR, 'I', (pointer + n + 3) & ~3)
        self._return(pointer)


def s32(value):
    return (value & 0xffffffff) - ((value & 0x80000000) << 1)


SIZE = {'i': 4, 'I': 4, 'h': 2, 'H': 2, 'B': 1, 'b': 1}
VOLUME_FIELDS = [(f'{name}_{axis}', offset + 4 * index, 'i') for name, offset in (('start', 0), ('previous_start', 0x10), ('end', 0x20), ('previous_end', 0x30))
                 for index, axis in enumerate('xyz')] + [('sound', 0x40, 'h'), ('bone', 0x43, 'B'), ('shape', 0x44, 'B'), ('state', 0x45, 'B'), ('kind', 0x46, 'B'),
                                                         ('damage', 0x47, 'B'), ('parity', 0x48, 'B'), ('owner', 0x4c, 'i')]
SHOT_FIELDS = [(f'{name}_{axis}', offset + 4 * index, 'i') for name, offset in (('position', 0), ('previous', 0x10)) for index, axis in enumerate('xyz')] + [
    (f'{name}_{axis}', offset + 2 * index, 'h') for name, offset in (('velocity', 0x20), ('direction', 0x28)) for index, axis in enumerate('xyz')] + [
    ('direction_pad', 0x2e, 'h'), ('active', 0x30, 'B'), ('speed', 0x31, 'B'), ('behaviour', 0x32, 'B'), ('mode', 0x33, 'B'), ('distance', 0x34, 'i'),
    ('power', 0x3c, 'h'), ('homing', 0x3e, 'h'), ('life', 0x40, 'h')]
EXTRA_FIELDS = [('last_hit_x', 0x91c, 'i'), ('last_hit_y', 0x920, 'i'), ('last_hit_z', 0x924, 'i'), ('second_joint_y', 0x96c, 'h'), ('first_joint_y', 0x96e, 'h')]
MATCH_GLOBALS = [('frame_counter', 0x800928e8, 'i'), ('rest_trail', 0x8009264e, 'B'), ('hit_x', 0x80092654, 'i'), ('hit_z', 0x80092658, 'i'),
                 ('hit_light_x', 0x80092a24, 'i'), ('hit_light_y', 0x80092a28, 'i'), ('hit_light_z', 0x80092a2c, 'i'), ('hit_light_level', 0x80092648, 'i'),
                 ('round_ticks', 0x8009294c, 'i'), ('decided', 0x80092638, 'i'), ('decided_ticks', 0x80092640, 'i'), ('outcome', 0x80092890, 'i'),
                 ('countdown', 0x8009263c, 'i'), ('draws', 0x80092918, 'i'), ('match_clock', 0x80092944, 'i'), ('round_number', 0x80092950, 'i'),
                 ('first_wins', 0x8009881e, 'h'), ('second_wins', 0x80097102, 'h'), ('result', 0x80050622, 'B'), ('human_winner', 0x800928fc, 'B'),
                 ('program', 0x80092794, 'i'), ('readout_0_start_clock', READOUTS + 0xc, 'i'), ('readout_0_last_clock', READOUTS + 0x10, 'i'),
                 ('readout_1_start_clock', READOUTS + 0x20, 'i'), ('readout_1_last_clock', READOUTS + 0x24, 'i'),
                 ('camera_eye_x', CAMERA_EYE, 'i'), ('camera_eye_y', CAMERA_EYE + 4, 'i'), ('camera_eye_z', CAMERA_EYE + 8, 'i'),
                 ('camera_reference_x', CAMERA_REFERENCE, 'i'), ('camera_reference_y', CAMERA_REFERENCE + 4, 'i'), ('camera_reference_z', CAMERA_REFERENCE + 8, 'i'),
                 ('camera_side_word', 0x8009290c, 'i'),
                 # Computer flags and level (80099d9d, 80099d9e, 80099d98), the practice behaviour (80099da2, cache 80092848), and the
                 # scripted bout's event start 800720d4 (8009293c, 80092900, the sequence timers, the script machine's pc and wait
                 # counter, the message words, and animation type record 80091144).
                 ('first_computer', 0x80099d9d, 'B'), ('second_computer', 0x80099d9e, 'B'), ('level', 0x80099d98, 'B'),
                 ('practice_behaviour', 0x80099da2, 'B'), ('shown_behaviour', 0x80092848, 'B'),
                 ('event_running', 0x8009293c, 'B'), ('event_phase', 0x80092900, 'i'), ('event_timer_0', 0x80092a00, 'i'), ('event_timer_1', 0x80092a10, 'i'),
                 ('event_timer_2', 0x80092a20, 'i'), ('script_pc', 0x800925f8, 'I'), ('script_wait', 0x800925fc, 'i'), ('message', 0x800925d4, 'i'),
                 ('message_shown', 0x800925d8, 'i'), ('event_animation_type', 0x80091144, 'B'), ('event_animation_next', 0x80091145, 'b')]
# Record words nothing reads in the fight (no load of these offsets in the program): +0xa8 (80078f6c), +0xf4 (80079008), the
# replay ring +0x9cc..+0x15cb and its pointers +0x15cc/+0x15d0, the +0x15d8 block (80078ed4), +0x15f6/+0x15f8 (80079088),
# the shadow primitives +0x1604..+0x1633 (80087ab0), and the fourth words copied from stack garbage: hit position +0x980,
# last hit +0x928, volume and projectile point words, the projectile tag +0x38 (read only by the trail effect 8007c880).
UNREAD = [(0xa8, 4), (0xf4, 4), (0x9cc, 0x15d4 - 0x9cc), (0x15d8, 0x10), (0x15f6, 4), (0x1604, 0x30), (0x928, 4), (0x980, 4)] + \
         [(0x104 + volume * 0x54 + word, 4) for volume in range(16) for word in (0xc, 0x1c, 0x2c, 0x3c)] + \
         [(0x64c + shot * 0x44 + word, 4) for shot in range(8) for word in (0xc, 0x1c, 0x38)]
UNREAD_GLOBALS = [(0x80092768, 8, 'height query plane scratch (fighter oracle TERRAIN_SCRATCH)'), (0x80092a30, 4, 'hit light fourth word'), (0x800928c0, 1, 'replay ring index'), (0x80092664, 1, 'frame skip countdown'),
                  (0x80092650, 4, 'volumes written this walk (no reader)'), (0x80092648, 4, 'modelled')]


class State:
    """The modelled state: names and a reader of the whole vector."""

    def __init__(self, machine, models, combos_tables):
        self.machine, self.models = machine, models
        self.names, self.readers = [], []
        peek = machine.peek
        names = list(machine.peek(fighter_oracle.COMBO_NAMES, '15I'))
        shot_name = peek(0x8009112c, 'I')[0]

        def name_index(value):
            if value == 0:
                return 17
            if value == 0x8006fc74:
                return 16
            if value == shot_name:
                return 15
            return names.index(value)

        for player in (0, 1):
            record, model = RECORDS[player], models[player]
            combos = model['combos']

            def entry(pointer, combos=combos):
                return -1 if pointer == REST_ENTRY else -2 if pointer == 0 else (pointer - combos) // 4

            for name, offset, fmt in fighter_oracle.FIELDS + EXTRA_FIELDS:
                if fmt == 'P':
                    self.add(f'p{player}.{name}', record + offset, 'I', entry)
                else:
                    self.add(f'p{player}.{name}', record + offset, fmt)
            shots = record + 0x64c
            self.add(f'p{player}.nearest_shot', record + 0x8f8, 'I', lambda pointer, shots=shots: -1 if not shots <= pointer < shots + 8 * 0x44 else (pointer - shots) // 0x44)
            for volume in range(16):
                for name, offset, fmt in VOLUME_FIELDS:
                    self.add(f'p{player}.vol{volume}.{name}', record + 0x104 + volume * 0x54 + offset, fmt)
                self.add(f'p{player}.vol{volume}.combo_entry', record + 0x104 + volume * 0x54 + 0x50, 'I', entry)
            for shot in range(8):
                for name, offset, fmt in SHOT_FIELDS:
                    self.add(f'p{player}.shot{shot}.{name}', record + 0x64c + shot * 0x44 + offset, fmt)
            self.add(f'p{player}.scale', model['payload'] + 0x10, 'h')
            started = record + 0x4e
            self.readers.append(lambda ram, started=started, model=model: self._counter(ram, started, model))
            self.names.append(f'p{player}.counter')
            for bone in range(model['bones']):
                node = model['nodes'] + NODE * bone
                for name, offset in (('rx', 0x44), ('ry', 0x46), ('rz', 0x48), ('tx', 0x2c), ('ty', 0x2e), ('tz', 0x30)):
                    self.add(f'p{player}.bone{bone}.{name}', node + offset, 'h')
                self.readers.append(lambda ram, node=node: (struct.unpack_from('<I', ram, struct.unpack_from('<I', ram, (node + 4) & PHYSICAL)[0] & PHYSICAL)[0] & 1) if struct.unpack_from('<I', ram, node & PHYSICAL)[0] == 1 else 0)
                self.names.append(f'p{player}.bone{bone}.hidden')
                for index, name in enumerate(('m00', 'm01', 'm02', 'm10', 'm11', 'm12', 'm20', 'm21', 'm22')):
                    self.add(f'p{player}.bone{bone}.{name}', node + 0x4c + 2 * index, 'h')
                for index, name in enumerate(('wx', 'wy', 'wz')):
                    self.add(f'p{player}.bone{bone}.{name}', node + 0x60 + 4 * index, 'i')
        for name, address, fmt in fighter_oracle.GLOBALS:
            if fmt == 'N':
                self.add(name, address, 'I', name_index)
            else:
                self.add(name, address, fmt)
        for player in (0, 1):
            self.add(f'readout_{player}_started', READOUTS + 8 + player * 0x14, 'I', name_index)
        for name, address, fmt in MATCH_GLOBALS:
            self.add(name, address, fmt)
        # The computer opponent's blocks (80096f30, 80096f64), every field but the owner pointer.
        for player in (0, 1):
            for name, offset, fmt in OPPONENT_BLOCK_FIELDS:
                self.add(f'block{player}.{name}', OPPONENT_BLOCKS[player] + offset, fmt)
        self.modelled = set()
        for player in (0, 1):
            record = RECORDS[player]
            for name, offset, fmt in fighter_oracle.FIELDS + EXTRA_FIELDS:
                self.modelled.update(range(record + offset, record + offset + SIZE.get(fmt, 4)))
            for offset, size in fighter_oracle.POINTERS.items():
                self.modelled.update(range(record + offset, record + offset + size))
            self.modelled.update(range(record + 0x8f8, record + 0x8fc))
            self.modelled.update(range(record + 0xf2, record + 0xf4))
            for volume in range(16):
                for name, offset, fmt in VOLUME_FIELDS:
                    at = record + 0x104 + volume * 0x54 + offset
                    self.modelled.update(range(at, at + SIZE[fmt]))
                self.modelled.update(range(record + 0x104 + volume * 0x54 + 0x50, record + 0x104 + volume * 0x54 + 0x54))
            for shot in range(8):
                for name, offset, fmt in SHOT_FIELDS:
                    at = record + 0x64c + shot * 0x44 + offset
                    self.modelled.update(range(at, at + SIZE[fmt]))
            for offset, size in UNREAD:
                self.modelled.update(range(record + offset, record + offset + size))
        for name, address, fmt in fighter_oracle.GLOBALS + MATCH_GLOBALS:
            self.modelled.update(range(address, address + SIZE.get(fmt, 4)))
        for address, size, reason in UNREAD_GLOBALS:
            self.modelled.update(range(address, address + size))
        self.modelled.update(range(READOUTS, READOUTS + 0x28))
        self.modelled.update(range(OPPONENT_BLOCKS[0], OPPONENT_BLOCKS[1] + 0x34))

    def add(self, name, address, fmt, convert=None):
        offset, code = (address & PHYSICAL), '<' + fmt
        if convert is None:
            self.readers.append(lambda ram: struct.unpack_from(code, ram, offset)[0])
        else:
            self.readers.append(lambda ram: convert(struct.unpack_from(code, ram, offset)[0]))
        self.names.append(name)

    def _counter(self, ram, started, model):
        slot = ram[started & PHYSICAL]
        return struct.unpack_from('<h', ram, (model['records'] + slot * 0x14 + 0x12) & PHYSICAL)[0] if slot < 48 else 0

    def read(self):
        ram = bytes(self.machine.cpu.mem_read(0, 0x200000))
        return [reader(ram) for reader in self.readers]


def changes(before, after):
    return [[index, value] for index, (old, value) in enumerate(zip(before, after)) if old != value]


def pads(generator, frames, player):
    """A scripted pad: runs of one intent (approach, attack strings, shots, jumps, guard, boost, idle)."""
    words, frame = [], 0
    directions = (0x1000, 0x2000, 0x4000, 0x8000, 0x3000, 0x6000, 0xc000, 0x9000)
    while frame < frames:
        intent = generator.choices(('move', 'attack', 'combo', 'shot', 'jump', 'guard', 'boost', 'idle', 'step'), (4, 8, 7, 3, 1, 2, 2, 1, 1))[0]
        length = generator.randint(3, 40)
        stick = generator.choice(directions)
        for tick in range(length):
            held = 0
            if intent in ('move', 'boost', 'jump') or intent == 'combo' and tick < 4:
                held |= stick
            if intent == 'boost':
                held |= 0x40
            if intent == 'guard':
                held |= 0x04
            if intent == 'attack' and tick % generator.choice((2, 4, 6)) == 0:
                held |= generator.choice((0x10, 0x20))
            if intent == 'combo' and tick % 5 == 1:
                held |= generator.choice((0x10, 0x20))
            if intent == 'shot' and tick % 12 == 0:
                held |= 0x08
            if intent == 'jump' and tick == 2:
                held |= 0x80
            if intent == 'step' and tick in (0, 3):
                held |= stick
            words.append(held)
        frame += length
    return words[:frames]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('disc', type=Path)
    parser.add_argument('--export-cases', type=Path, required=True)
    parser.add_argument('--bouts', type=int, default=12)
    parser.add_argument('--frames', type=int, default=600)
    parser.add_argument('--seed', type=int, default=0xba771)
    parser.add_argument('--gears', type=int, nargs='*')
    parser.add_argument('--coverage', action='store_true')
    parser.add_argument('--pairs', help='comma-separated first:second Gear pairs, one bout each')
    parser.add_argument('--debug-hits', action='store_true')
    parser.add_argument('--practice', action='store_true', help='game kind 4: player 2 runs the practice step 8008f280 with a behaviour per bout')
    parser.add_argument('--rubber-band', action='store_true', help='the scripted bout (launch 2): 800928c4 = 1, player 2 computer-driven; a bout ends when the event sequence starts')
    parser.add_argument('--behaviours', help='comma-separated practice behaviours, one per bout (default bout %% 14)')
    parser.add_argument('--start-hp', help='first:second HP written after the round init (oracle only, to reach the event early)')
    args = parser.parse_args()
    generator = random.Random(args.seed)
    with XenogearsDisc(args.disc) as disc:
        executable, overlay = disc.executable(), unpack(disc.file(35))
        rules = unpack(battling_file(disc, DATA_DIRECTORY, RULES_FILE_ID))
        terrain_file = unpack(disc.file(48))
        gear_files = {}

        def gear_file(gear):
            if gear not in gear_files:
                gear_files[gear] = unpack(gear_model_file(disc, gear))
            return gear_files[gear]

        class_bits = gear_class_bits(overlay)
        story = [(0, 5), (0, 18), (0, 28), (0, 23), (0, 19), (0, 21), (0, 20), (0, 24), (0, 17)]
        pairs = [story[index % len(story)] if index < len(story) else (generator.randrange(GEAR_COUNT), generator.randrange(GEAR_COUNT)) for index in range(args.bouts)]
        if args.pairs:
            pairs = [tuple(int(gear) for gear in pair.split(':')) for pair in args.pairs.split(',')]
        if args.gears:
            pairs = [(args.gears[0], args.gears[1])] * args.bouts
        bouts, totals = [], dict(frames=0, hits=0, shots=0, knockouts=0, rounds=0, volumes=0)
        executed = set()
        names = None
        for bout, (first, second) in enumerate(pairs):
            machine = Machine(executable, overlay, rules, terrain_file)
            machine.rules_header = rules
            models = [machine.gear(player, gear, gear_file(gear), class_bits[gear]) for player, gear in ((0, first), (1, second))]
            # Globals of a field bout (80085654..800857dc) with both players on pads for the oracle.
            machine.poke(0x800928c8, 'i', 1)
            machine.poke(0x80092790, 'i', 1)
            machine.poke(0x80092794, 'i', 1)
            machine.poke(0x8009292c, 'i', 0x100)
            machine.poke(0x800928c4, 'B', 0)
            machine.poke(0x80092884, 'B', 0)
            machine.poke(0x80099d9d, '3B', 0, 0, 2)
            if args.practice:
                # 80085780..8008579c (rule 1): player 2 computer-driven, game kind 4; the behaviour as the practice menu leaves it.
                machine.poke(0x800928c8, 'i', 4)
                machine.poke(0x80099d9d, '3B', 0, 1, 0)
                behaviour = int(args.behaviours.split(',')[bout]) if args.behaviours else bout % 14
                machine.poke(0x80099da2, 'B', behaviour)
                machine.poke(0x80092848, 'B', generator.choice((behaviour, generator.randrange(14))))
                machine.poke(0x80099d98, 'B', generator.randrange(3))
                machine.allowed.add(0x8008f280)
            if args.rubber_band:
                # 80085680..80085694 and 80085728 (launch 2, rule 0): the scripted bout, no tether, player 2 computer-driven.
                machine.poke(0x800928c4, 'B', 1)
                machine.poke(0x80099d9d, '3B', 0, 1, 0)
                machine.poke(0x80099d98, 'B', generator.randrange(3))
                machine.allowed.add(0x800720d4)
            machine.poke(0x800928e8, 'i', generator.choice((0, 0x100, generator.randrange(1 << 20))))
            machine.poke(base.SEED, 'I', generator.getrandbits(32))
            machine.poke(0x80092950, 'i', 0)
            pre = State(machine, models, None).read()
            machine.call(ROUND_INIT)
            if args.debug_hits:
                def show(cpu, address, size, user):
                    a1 = cpu.reg_read(UC_MIPS_REG_A1)
                    print('800740e4', hex(cpu.reg_read(UC_MIPS_REG_A0)), hex(a1), bytes(cpu.mem_read(a1 & PHYSICAL, 8)).hex(), cpu.reg_read(UC_MIPS_REG_A2))
                machine.cpu.hook_add(UC_HOOK_CODE, show, begin=0x800740e4, end=0x800740e4)
                def vol(cpu, a, s, u):
                    sp = cpu.reg_read(UC_MIPS_REG_SP)
                    print('80073cec', [x - (1 << 32) if x >> 31 else x for x in struct.unpack('<4I', bytes(cpu.mem_read(cpu.reg_read(UC_MIPS_REG_A0) & PHYSICAL, 16)))],
                          [x - (1 << 32) if x >> 31 else x for x in struct.unpack('<4I', bytes(cpu.mem_read(cpu.reg_read(UC_MIPS_REG_A1) & PHYSICAL, 16)))],
                          [hex(x) for x in struct.unpack('<3I', bytes(cpu.mem_read((sp + 0x10) & PHYSICAL, 12)))])
                machine.cpu.hook_add(UC_HOOK_CODE, vol, begin=0x80073cec, end=0x80073cec)
                def mv(cpu, a, s, u):
                    g = machine.retail.gte
                    a1 = cpu.reg_read(UC_MIPS_REG_A1)
                    print('mvmva', g.rotation, g.translation, g.vector, 'node', hex(a1), struct.unpack('<9h', bytes(cpu.mem_read((a1 + 0x4c) & PHYSICAL, 18))), struct.unpack('<3i', bytes(cpu.mem_read((a1 + 0x60) & PHYSICAL, 12))))
                machine.cpu.hook_add(UC_HOOK_CODE, mv, begin=0x80073c20, end=0x80073c20)
                machine.cpu.hook_add(UC_HOOK_CODE, lambda cpu, a, s, u: print('owner store s3', hex(cpu.reg_read(UC_MIPS_REG_0 + 19)), 's0', hex(cpu.reg_read(UC_MIPS_REG_0 + 16))), begin=0x800745b0, end=0x800745b0)
                machine.cpu.hook_add(UC_HOOK_CODE, lambda cpu, a, s, u: print('tag', hex(cpu.reg_read(UC_MIPS_REG_A1)), hex(cpu.reg_read(UC_MIPS_REG_A2)), 'ret', hex(cpu.reg_read(UC_MIPS_REG_V0))), begin=0x8007412c, end=0x8007412c)
            for player, x in ((0, 0x3e80), (1, 0x4080)):
                machine.poke(RECORDS[player], '3i', x, 0, 0x3f80)
            round_init = State(machine, models, None).read() if args.start_hp else None
            if args.start_hp:
                hp_offset = dict((name, offset) for name, offset, fmt in fighter_oracle.FIELDS)['hp']
                for player, hp in enumerate(int(value) for value in args.start_hp.split(':')):
                    machine.poke(RECORDS[player] + hp_offset, 'h', hp)
            state = State(machine, models, None)
            names = state.names
            current = state.read()
            initial = list(current)
            frames = []
            scripts = [pads(generator, args.frames, 0), pads(generator, args.frames, 1)]
            previous = [0, 0]
            trace = machine.cpu.hook_add(UC_HOOK_CODE, lambda cpu, address, size, user: executed.add(address), begin=0x80072170, end=0x8007b390) if args.coverage else None
            for frame in range(args.frames):
                held = [scripts[0][frame], scripts[1][frame]]
                first_sample = [(held[0], held[0] & ~previous[0]), (held[1], held[1] & ~previous[1])]
                second_sample = [(held[0], 0), (held[1], 0)]
                previous = held
                machine.samples = [first_sample, second_sample]
                record = dict(samples=[[first_sample[0][0], first_sample[0][1], first_sample[1][0], first_sample[1][1]],
                                       [second_sample[0][0], second_sample[0][1], second_sample[1][0], second_sample[1][1]]], stages=[])
                machine.poke(0x800928e8, 'i', machine.peek(0x800928e8, 'i')[0] + 1)
                after = state.read()
                record['stages'].append(['frame', changes(current, after)])
                current = after
                before_ram = bytes(machine.cpu.mem_read(0x80000000 & PHYSICAL, 0x200000))

                def capture(name):
                    nonlocal current
                    after = state.read()
                    record['stages'].append([name, changes(current, after)])
                    current = after

                machine.capture = capture
                machine.stale = []
                # The main task's $s2 (800852c4: the 8002c59c object) is still live in the update; the Perfect Works
                # rebalanced stagger clamp stores at its +0xc8 (800770bc). It is given a heap word the check ignores.
                machine.cpu.reg_write(UC_MIPS_REG_S2, MAIN_OBJECT)
                machine.call(FRAME, RECORDS[0], RECORDS[1])
                machine.capture = None
                machine.samples = []
                if machine.event_stopped:
                    # The event started this frame (800720d4 from the round state); the stages up to 'model' are compared.
                    after_ram = bytes(machine.cpu.mem_read(0x80000000 & PHYSICAL, 0x200000))
                    unmodelled = [offset | 0x80000000 for offset in range(0x200000) if before_ram[offset] != after_ram[offset]
                                  and not ((offset | 0x80000000) in state.modelled or base.STACK - 0x2000 <= (offset | 0x80000000) < base.STACK
                                           or MODELS[0] <= (offset | 0x80000000) < MODELS[1] + 0x8000 or HEAP <= (offset | 0x80000000) < HEAP + 0x60000
                                           or 0x8005948c <= (offset | 0x80000000) < 0x80059578)]
                    assert not unmodelled, f'bout {bout} event frame {frame}: writes of unmodelled memory ' + ', '.join(f'{address:#x}' for address in unmodelled[:12])
                    record['event'] = 1
                    frames.append(record)
                    totals['frames'] += 1
                    totals['events'] = totals.get('events', 0) + 1
                    program = machine.peek(0x80092794, 'i')[0]
                    break
                program = machine.peek(0x80092794, 'i')[0]
                if program == 1:
                    machine.stale = []
                    machine.call(CAMERA, RECORDS[0], RECORDS[1])
                    record['camera_stale'] = [value for caller, value in machine.stale]
                after = state.read()
                record['stages'].append(['camera', changes(current, after)])
                current = after
                for player in (0, 1):
                    root = models[player]['root']
                    machine.poke(root + 0x46, 'h', s16(machine.peek(RECORDS[player] + 0x54, 'i')[0]))
                    # Types 0 and 1 compose their matrices alike (8008a97c..8008a9f4); type 1 then draws the model
                    # (8008aa24..). The draw is skipped by presenting the model nodes as type 0 for the call.
                    model = models[player]
                    typed = [model['nodes'] + NODE * bone for bone in range(model['bones']) if machine.peek(model['nodes'] + NODE * bone, 'I')[0] == 1]
                    for node in typed:
                        machine.poke(node, 'I', 0)
                    machine.call(TRAVERSE, root)
                    for node in typed:
                        machine.poke(node, 'I', 1)
                after = state.read()
                record['stages'].append(['traverse', changes(current, after)])
                current = after
                after_ram = bytes(machine.cpu.mem_read(0x80000000 & PHYSICAL, 0x200000))
                unmodelled = set()
                for page in range(0, 0x200000, 0x1000):
                    if before_ram[page:page + 0x1000] == after_ram[page:page + 0x1000]:
                        continue
                    for offset in range(page, page + 0x1000):
                        if before_ram[offset] != after_ram[offset]:
                            address = offset | 0x80000000
                            if address in state.modelled or base.STACK - 0x2000 <= address < base.STACK or MODELS[0] <= address < MODELS[1] + 0x8000 \
                                    or HEAP <= address < HEAP + 0x60000 or 0x8005948c <= address < 0x80059578:
                                continue
                            unmodelled.add(address)
                assert not unmodelled, f'bout {bout} frame {frame}: writes of unmodelled memory ' + ', '.join(f'{address:#x}' for address in sorted(unmodelled)[:12])
                frames.append(record)
                totals['frames'] += 1
                index = names.index
                for player in (0, 1):
                    if current[index(f'p{player}.pending_reaction')]:
                        totals['hits'] += 1
                if program != 1:
                    totals['rounds'] += 1
                    break
            if trace is not None:
                machine.cpu.hook_del(trace)
            totals['knockouts'] += sum(1 for player in (0, 1) if current[names.index(f'p{player}.flags')] & 0x800000)
            bouts.append(dict(gears=[first, second], names=names, pre=pre, initial=initial, frames=frames, **({'round_init': round_init} if round_init else {})))
            print(f'bout {bout}: gears {first} vs {second} frames {len(frames)} program {program} hp {current[names.index("p0.hp")]}/{current[names.index("p1.hp")]}', flush=True)
        args.export_cases.parent.mkdir(parents=True, exist_ok=True)
        args.export_cases.write_text(json.dumps(dict(schema=1, terrain=list(struct.unpack_from('<16384I', terrain_file, 0)), bouts=bouts), separators=(',', ':')))
    if args.coverage:
        (args.export_cases.with_suffix('.executed')).write_text(' '.join(f'{a:x}' for a in sorted(executed)))
        routines = {'projectiles': (0x80073644, 0x80073b7c), 'spawn': (0x80073424, 0x80073644), 'point': (0x80073b7c, 0x80073ca4), 'volumes': (0x80073ca4, 0x80073de4),
                    'record': (0x800740e4, 0x80074678), 'events': (0x80074678, 0x80074998), 'parts': (0x80074998, 0x80074ab4), 'clock': (0x80074ba4, 0x80075060),
                    'result': (0x80075060, 0x800751c8), 'round': (0x800751c8, 0x8007570c), 'segment': (0x80075750, 0x80075888), 'segment_hit': (0x80075888, 0x80075a4c),
                    'quad': (0x80075a4c, 0x80075b50), 'hits': (0x80075b50, 0x80076438), 'snap': (0x80078154, 0x80078194), 'body': (0x8007920c, 0x800796b8),
                    'update': (0x80079df0, 0x8007a21c)}
        print('XENO_BATTLING_MATCH_COVERAGE ' + ' '.join(f'{name}={sum(1 for a in range(b, e, 4) if a in executed)}/{(e - b) // 4}' for name, (b, e) in routines.items()))
    print(f'XENO_BATTLING_MATCH_RETAIL_EXPORT bouts={len(bouts)} frames={totals["frames"]} hit_ticks={totals["hits"]} decided={totals["rounds"]} events={totals.get("events", 0)} executed={len(executed)}')


if __name__ == '__main__':
    main()
