# SPDX-License-Identifier: AGPL-3.0-only
"""Export owned-retail cases for the geometry helpers of the Battling fighter simulation.

The Battling program (disc file 35 at 8006faf0) does its geometry with kernel
helpers and a few routines of its own. This offline oracle loads the original
executable and program into Unicorn, runs the routines below with chosen
inputs, and writes the cases for XenoDomainContracts to replay through
runtime/battling (BattlingMath, BattlingPose, BattlingTerrain, BattlingRandom).

Executed as plain MIPS code (no coprocessor): kernel sin 8003f8b0, cos
8003f8cc, ratan2 8004b32c, RotMatrix 8003f738, rand 8003fa38, the matrix
transpose 8004a8ec; program angle step 8008b650, terrain load loop
80082138..80082154 and surface word 800828c4.

Executed with a modelled geometry coprocessor: Unicorn has no COP2, so every
COP2 move and command of the routines below is intercepted and carried out by
the Gte class here (register widths, 44-bit sums, the 12-bit shift and IR
saturation as documented for the PlayStation; only MVMVA with the rotation
matrix, SQR, OP, GPF and the leading-bit counter are needed, anything else
stops the oracle). Kernel SquareRoot0 80048c4c, Square0 8004a414, VectorNormalS
80048d68, MulMatrix0 8004920c, CompMatrix 8004931c, ApplyMatrixLV 8004947c,
ApplyRotMatrixLV 8004998c, OuterProduct 8004a4d8 (through the plane builder
8002db84); program distances 80088754, 800887a4, 80088838, root scale
800731f8, node traversal 8008a7e0 (on a synthetic node tree linked by the
program's own 80089c88), terrain height 80082488 and wall slide 800828f8.

Original tables, terrain cells and the exported cases stay local.
"""
import argparse
import json
import math
import random
import struct
import sys
from pathlib import Path

from unicorn import Uc, UC_ARCH_MIPS, UC_MODE_MIPS32, UC_MODE_LITTLE_ENDIAN, UC_HOOK_CODE
from unicorn.mips_const import UC_MIPS_REG_0, UC_MIPS_REG_A0, UC_MIPS_REG_PC, UC_MIPS_REG_RA, UC_MIPS_REG_SP, UC_MIPS_REG_V0

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from oracle.battling import GEAR_COUNT, gear_container, gear_model_file


def rebalanced(overlay):
    """Whether the Battling program holds the Perfect Works Build rebalance, by the ranges and hashes BattlingProgram.cs
    keeps (one source for both): False for retail, True for the rebalance, an error for any other words."""
    import hashlib, re
    source = (Path(__file__).resolve().parent.parent / 'gameplay/runtime/battling/BattlingProgram.cs').read_text()
    ranges = [int(value, 16) for value in re.findall(r'0x[0-9a-f]+', re.search(r'RebalancedRanges=\s*\[(.*?)\];', source, re.S).group(1))]
    retail, patched = re.search(r'RetailRulesHash="([0-9a-f]+)", RebalancedRulesHash="([0-9a-f]+)"', source).groups()
    digest = hashlib.sha256(b''.join(overlay[start - OVERLAY:end - OVERLAY] for start, end in zip(ranges[::2], ranges[1::2]))).hexdigest()
    assert digest in (retail, patched), 'the Battling program holds an unported rewrite'
    return digest == patched
from oracle.xenogears_disc import XenogearsDisc, unpack

OVERLAY = 0x8006faf0
KERNEL_WORDS = {0x8003f738: 0x8c890000, 0x8003f8b0: 0x30840fff, 0x8003f8cc: 0x30840fff, 0x8003fa38: 0x3c0341c6, 0x8004b32c: 0x00003021,
                0x80048c4c: 0x4884f000, 0x80048d68: 0x8c880000, 0x80048dd8: 0x48884800, 0x8004920c: 0x8c880000, 0x8004931c: 0x8c880000,
                0x8004947c: 0x8c880000, 0x8004998c: 0x8c880000, 0x80049d9c: 0x8ca80000, 0x80049efc: 0x8c880000, 0x8004a414: 0xc8890000,
                0x8004a4d8: 0x484d0000, 0x8004a8ec: 0x00a01021, 0x8002db84: 0x27bdffb0, 0x8002dc9c: 0x00801821}
OVERLAY_WORDS = {0x800731f8: 0x8c890000, 0x80082138: 0x84820000, 0x80082488: 0x27bdff90, 0x800828c4: 0x8c830000, 0x800828f8: 0x27bdff60,
                 0x800829d8: 0x27a40010, 0x80088754: 0x27bdffd8, 0x800887a4: 0x27bdffd8, 0x80088838: 0x27bdffd8, 0x80089c88: 0xaca4008c,
                 0x8008a7e0: 0x27bdffe0, 0x8008b650: 0x27bdffe0}
# Code ranges whose COP2 instructions are modelled.
GTE_RANGES = ((0x80048c4c, 0x80048e94), (0x8004920c, 0x80049608), (0x8004998c, 0x80049ac4), (0x80049efc, 0x80049f28), (0x8004a414, 0x8004a438),
              (0x8004a4d8, 0x8004a52c), (0x800731f8, 0x800732ac), (0x80088754, 0x800888ac))
SIN, COS, RATAN2, ROT_MATRIX, RAND = 0x8003f8b0, 0x8003f8cc, 0x8004b32c, 0x8003f738, 0x8003fa38
SQUARE_ROOT, VECTOR_NORMAL, MUL_MATRIX, COMP_MATRIX, APPLY_MATRIX, TRANSPOSE = 0x80048c4c, 0x80048d68, 0x8004920c, 0x8004931c, 0x8004947c, 0x8004a8ec
LENGTH_XZ, DISTANCE, DISTANCE_XZ, SCALE, ATTACH, TRAVERSE, APPROACH = 0x80088754, 0x800887a4, 0x80088838, 0x800731f8, 0x80089c88, 0x8008a7e0, 0x8008b650
TERRAIN_LOAD, TERRAIN_LOAD_END, HEIGHT, SURFACE, WALL, WALL_LOOP = 0x80082138, 0x8008215c, 0x80082488, 0x800828c4, 0x800828f8, 0x800829d8
SINE_TABLE, ROOT_TABLE, INVERSE_ROOT_TABLE, OCTANT_TABLE = 0x800523f0, 0x80056a00, 0x80056b94, 0x80057030
SEED, TERRAIN_POINTER, PLANE_NORMAL, PARENT_LIGHT, RENDER_ORIGIN = 0x8005a1fc, 0x800928dc, 0x80092768, 0x8009289c, 0x80096fa8
RETURN, STACK = 0x801ff000, 0x801fe000
# Scratch memory: arguments, the node tree and a terrain buffer.
ARGS, NODES, PAYLOAD, TERRAIN = 0x80180000, 0x80100000, 0x80140000, 0x80150000
# 800828f8 reads this never-written word of its frame as the Y of the vector it normalizes.
WALL_STALE_Y = STACK - 0xa0 + 0x14
PHYSICAL = 0x1fffffff


def s16(value):
    return ((value + 0x8000) & 0xffff) - 0x8000


def s32(value):
    return ((value + 0x80000000) & 0xffffffff) - 0x80000000


class Gte:
    """The subset of the PlayStation geometry coprocessor used by the routines above."""

    def __init__(self):
        self.vector = [0, 0, 0]          # VX0, VY0, VZ0
        self.ir = [0, 0, 0, 0]           # IR0..IR3
        self.mac = [0, 0, 0, 0]          # MAC0..MAC3
        self.rotation = [0] * 9          # RT11..RT33
        self.leading = 0                 # LZCS

    def write_data(self, register, value):
        if register == 0:
            self.vector[0], self.vector[1] = s16(value), s16(value >> 16)
        elif register == 1:
            self.vector[2] = s16(value)
        elif 8 <= register <= 11:
            self.ir[register - 8] = s16(value)
        elif 25 <= register <= 27:
            self.mac[register - 24] = s32(value)
        elif register == 30:
            self.leading = s32(value)
        else:
            raise NotImplementedError(f'COP2 data register {register} write')

    def read_data(self, register):
        if register == 0:
            return (self.vector[0] & 0xffff) | (self.vector[1] & 0xffff) << 16
        if register == 1:
            return self.vector[2] & 0xffffffff
        if 8 <= register <= 11:
            return self.ir[register - 8] & 0xffffffff
        if 25 <= register <= 27:
            return self.mac[register - 24] & 0xffffffff
        if register == 31:
            value = self.leading if self.leading >= 0 else ~self.leading
            return 32 - value.bit_length()
        raise NotImplementedError(f'COP2 data register {register} read')

    def write_control(self, register, value):
        if register < 4:
            self.rotation[register * 2], self.rotation[register * 2 + 1] = s16(value), s16(value >> 16)
        elif register == 4:
            self.rotation[8] = s16(value)
        else:
            raise NotImplementedError(f'COP2 control register {register} write')

    def read_control(self, register):
        if register < 4:
            return (self.rotation[register * 2] & 0xffff) | (self.rotation[register * 2 + 1] & 0xffff) << 16
        if register == 4:
            return self.rotation[8] & 0xffffffff
        raise NotImplementedError(f'COP2 control register {register} read')

    def _store(self, index, value, shift, positive):
        # MAC keeps the low 32 bits of the shifted 44-bit sum; IR saturates that value.
        value = s32(value >> shift)
        self.mac[index] = value
        self.ir[index] = max(0 if positive else -0x8000, min(0x7fff, value))

    def command(self, word):
        shift, matrix, vector, translation, positive, function = 12 * (word >> 19 & 1), word >> 17 & 3, word >> 15 & 3, word >> 13 & 3, bool(word >> 10 & 1), word & 0x3f
        ir = self.ir
        if function == 0x12:    # MVMVA
            if matrix != 0 or translation != 3 or vector not in (0, 3):
                raise NotImplementedError(f'MVMVA variant {word:#x}')
            source = self.vector if vector == 0 else ir[1:]
            sums = []
            for row in range(3):
                total = 0
                for column in range(3):
                    total += self.rotation[row * 3 + column] * source[column]
                    total = ((total + (1 << 43)) & ((1 << 44) - 1)) - (1 << 43)
                sums.append(total)
            for row in range(3):
                self._store(row + 1, sums[row], shift, positive)
        elif function == 0x28:  # SQR
            for index in (1, 2, 3):
                self._store(index, ir[index] * ir[index], shift, positive)
        elif function == 0x0c:  # OP: the matrix diagonal crossed with IR
            d1, d2, d3 = self.rotation[0], self.rotation[4], self.rotation[8]
            products = (d2 * ir[3] - d3 * ir[2], d3 * ir[1] - d1 * ir[3], d1 * ir[2] - d2 * ir[1])
            for index in (1, 2, 3):
                self._store(index, products[index - 1], shift, positive)
        elif function == 0x3d:  # GPF (the colour FIFO it also pushes is not read by these routines)
            products = [ir[index] * ir[0] for index in (1, 2, 3)]
            for index in (1, 2, 3):
                self._store(index, products[index - 1], shift, positive)
        else:
            raise NotImplementedError(f'COP2 command {word:#x}')


class Retail:
    def __init__(self, executable, overlay):
        load, size = struct.unpack_from('<II', executable, 24)
        self.cpu = cpu = Uc(UC_ARCH_MIPS, UC_MODE_MIPS32 | UC_MODE_LITTLE_ENDIAN)
        cpu.mem_map(0, 0x200000)
        cpu.mem_write(load & PHYSICAL, executable[2048:2048 + size])
        cpu.mem_write(OVERLAY & PHYSICAL, overlay)
        for address, word in KERNEL_WORDS.items():
            assert struct.unpack_from('<I', executable, 2048 + address - load)[0] == word, f'Requires the original US kernel ({address:#x}).'
        for address, word in OVERLAY_WORDS.items():
            assert struct.unpack_from('<I', overlay, address - OVERLAY)[0] == word, f'Requires the original US Battling program ({address:#x}).'
        self.executable, self.load = executable, load
        self.gte = Gte()
        self.gte_steps = 0
        self.wall_rounds = 0
        self.words = {}
        for begin, end in GTE_RANGES:
            for address in range(begin, end, 4):
                word = self.word(address)
                if word >> 26 not in (0x12, 0x32, 0x3a):
                    continue
                before = self.word(address - 4)
                # A modelled instruction is skipped by rewriting PC, which a delay slot cannot survive.
                assert before >> 26 not in (1, 2, 3, 4, 5, 6, 7) and not (before >> 26 == 0 and before & 0x3f in (8, 9)), f'COP2 instruction in a delay slot at {address:#x}'
                self.words[address] = word
                cpu.hook_add(UC_HOOK_CODE, self._coprocessor, begin=address, end=address)
        cpu.hook_add(UC_HOOK_CODE, self._wall_round, begin=WALL_LOOP, end=WALL_LOOP)

    def table(self, address, count):
        return list(struct.unpack_from(f'<{count}h', self.executable, 2048 + address - self.load))

    def word(self, address):
        return struct.unpack('<I', self.cpu.mem_read(address & PHYSICAL, 4))[0]

    def _wall_round(self, cpu, address, size, user):
        self.wall_rounds += 1

    def _coprocessor(self, cpu, address, size, user):
        word, gte = self.words[address], self.gte
        operation, target, register = word >> 26, UC_MIPS_REG_0 + (word >> 16 & 31), word >> 11 & 31
        if operation == 0x12:
            if word & 1 << 25:
                gte.command(word)
            elif word >> 21 & 31 == 0:      # mfc2
                cpu.reg_write(target, gte.read_data(register))
            elif word >> 21 & 31 == 2:      # cfc2
                cpu.reg_write(target, gte.read_control(register))
            elif word >> 21 & 31 == 4:      # mtc2
                gte.write_data(register, cpu.reg_read(target))
            elif word >> 21 & 31 == 6:      # ctc2
                gte.write_control(register, cpu.reg_read(target))
            else:
                raise NotImplementedError(f'COP2 instruction {word:#x}')
        else:
            memory = (cpu.reg_read(UC_MIPS_REG_0 + (word >> 21 & 31)) + s16(word)) & PHYSICAL
            if operation == 0x32:           # lwc2
                gte.write_data(word >> 16 & 31, struct.unpack('<I', cpu.mem_read(memory, 4))[0])
            else:                           # swc2
                cpu.mem_write(memory, struct.pack('<I', gte.read_data(word >> 16 & 31)))
        self.gte_steps += 1
        cpu.reg_write(UC_MIPS_REG_PC, address + 4)

    def poke(self, address, fmt, *values):
        self.cpu.mem_write(address & PHYSICAL, struct.pack('<' + fmt, *values))

    def peek(self, address, fmt):
        return list(struct.unpack('<' + fmt, self.cpu.mem_read(address & PHYSICAL, struct.calcsize('<' + fmt))))

    def call(self, entry, *arguments, count=200000, until=RETURN):
        cpu = self.cpu
        for index, value in enumerate(arguments):
            cpu.reg_write(UC_MIPS_REG_A0 + index, value & 0xffffffff)
        cpu.reg_write(UC_MIPS_REG_SP, STACK)
        cpu.reg_write(UC_MIPS_REG_RA, RETURN)
        cpu.emu_start(entry, until, count=count)
        self.finished = cpu.reg_read(UC_MIPS_REG_PC) == until
        return s32(cpu.reg_read(UC_MIPS_REG_V0))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('disc', type=Path)
    parser.add_argument('--export-cases', type=Path, required=True)
    parser.add_argument('--random-cases', type=int, default=20000)
    args = parser.parse_args()
    with XenogearsDisc(args.disc) as disc:
        executable, overlay, terrain_file = disc.executable(), unpack(disc.file(35)), unpack(disc.file(48))
        gears = [unpack(gear_model_file(disc, gear)) for gear in range(GEAR_COUNT)]
    assert len(terrain_file) >= 0x10000, 'Requires the original Battling terrain file.'
    retail = Retail(executable, overlay)
    call, poke, peek = retail.call, retail.poke, retail.peek
    generator = random.Random(0xba77)
    count = args.random_cases
    word = lambda: generator.randint(-32768, 32767)
    wide = lambda: generator.choice((generator.randint(-32768, 32767), generator.randint(-0x100000, 0x100000), generator.randint(-2**31, 2**31 - 1)))

    # Tables. The sine, root and inverse-root tables follow closed forms, which the runtime generates; the arctangent octant does not.
    sine, root, inverse_root, octant = retail.table(SINE_TABLE, 8192), retail.table(ROOT_TABLE, 192), retail.table(INVERSE_ROOT_TABLE, 192), retail.table(OCTANT_TABLE, 1025)
    assert all(sine[2 * index] == round(4096 * math.sin(index * math.pi / 2048)) and sine[2 * index + 1] == round(4096 * math.cos(index * math.pi / 2048)) for index in range(4096))
    assert all(root[index] == math.floor(math.sqrt((index + 64) / 64) * 4096) and inverse_root[index] == math.floor(4096 / math.sqrt((index + 64) / 64)) for index in range(192))

    # Sine and cosine: every table entry, then operands outside one turn.
    angles = list(range(4096)) + [-1, -0x400, -0x1000, -0x7fff, 0x1000, 0x1400, 0x7fffffff, -0x80000000] + [wide() for _ in range(2000)]
    trig = [[angle, call(SIN, angle), call(COS, angle)] for angle in angles]
    assert call(SIN, 0x400) == 4096 and call(COS, 0x800) == -4096 and call(SIN, 0xc00) == -4096 and call(COS, 0) == 4096

    edges = [-32768, -32767, -4097, -1024, -1023, -2, -1, 0, 1, 2, 1023, 1024, 4097, 32767]
    pairs = {(a, b) for a in edges for b in edges} | {(0x300000, 0x600000), (0x600000, 0x300000), (-0x300000, 0x600001), (0x7fffff, 0x200000), (0x2003fe, 0x2003ff), (0x7fffffff, 0x7fffffff), (-0x7fffffff, 1)}
    while len(pairs) < count:
        scale = generator.choice((0x8000, 0x8000, 0x400000, 0x7fffffff))
        pairs.add((generator.randint(-scale, scale), generator.randint(-scale, scale)))
    arctangents = [[a, b, call(RATAN2, a, b)] for a, b in sorted(pairs)]
    assert all(-0x800 <= angle <= 0x800 for _, _, angle in arctangents)
    assert call(RATAN2, 0, 0) == 0 and call(RATAN2, 1, 0) == 0x400 and call(RATAN2, 0, -1) == 0x800 and call(RATAN2, -1, 0) == -0x400

    # SquareRoot0: a negative operand other than -1 indexes kernel data in front of the table, so only 0.. is a rule.
    operands = [-1, 0, 1, 2, 3, 4, 15, 16, 17, 63, 64, 65, 255, 256, 0x3e80 * 0x3e80, 0x7fffffff, 0x40000000, 0x3fffffff] + [1 << bit for bit in range(31)] + [(1 << bit) - 1 for bit in range(1, 31)]
    operands += [generator.randint(0, (1 << generator.randint(1, 31)) - 1) for _ in range(count)]
    roots = [[value, call(SQUARE_ROOT, value)] for value in operands]
    assert all(abs(result - math.sqrt(value)) <= math.sqrt(value) / 64 + 1 for value, result in roots if value >= 0x10000), 'The modelled leading-bit counter disagrees with a square root.'

    def squares(*values):
        return sum(s16(value) ** 2 for value in values) & 0xffffffff

    lengths, distances = [], []
    while len(lengths) < count:
        vector = [generator.choice((generator.randint(-0x400, 0x400), word(), wide())) for _ in range(3)]
        if squares(vector[0], vector[2]) < 0x80000000:
            poke(ARGS, '3i', *vector)
            lengths.append(vector + [call(LENGTH_XZ, ARGS)])
    while len(distances) < count:
        scale = generator.choice((0x8000, 0x8000, 0x2000, 0x7fffffff))
        a, b = [generator.randint(-scale, scale) for _ in range(3)], [generator.randint(-scale, scale) for _ in range(3)]
        if generator.random() < 0.5:
            b[1] = a[1] + generator.randint(-0x600, 0x600)
        delta = [s32(b[axis] - a[axis]) for axis in range(3)]
        if squares(*delta) >= 0x80000000 or squares(delta[0], delta[2]) >= 0x80000000:
            continue
        poke(ARGS, '3i', *a)
        poke(ARGS + 0x10, '3i', *b)
        distances.append(a + b + [call(DISTANCE, ARGS, ARGS + 0x10), call(DISTANCE_XZ, ARGS, ARGS + 0x10)])
    poke(ARGS, '3i', 3000, 12345, -4000)
    assert call(LENGTH_XZ, ARGS) == call(SQUARE_ROOT, 3000 * 3000 + 4000 * 4000), '80088754 measures X and Z only.'

    def matrix_at(address):
        values = peek(address, '9h2x3i')
        return values

    def put_matrix(address, values):
        poke(address, '9h2x3i', *values)

    def rotation(rx, ry, rz):
        poke(ARGS + 0x100, '3h', rx, ry, rz)
        call(ROT_MATRIX, ARGS + 0x100, ARGS + 0x120)
        return peek(ARGS + 0x120, '9h')

    rotations = []
    for index in range(count):
        angles = [generator.choice((0, 0x400, 0x800, 0xc00, -0x400)) for _ in range(3)] if index < 200 else [word() for _ in range(3)]
        rotations.append(angles + rotation(*angles))
    assert rotation(0, 0, 0) == [4096, 0, 0, 0, 4096, 0, 0, 0, 4096]
    probe = rotation(300, 700, -500)

    def reference(axis, angle):
        c, s = math.cos(angle * math.pi / 2048), math.sin(angle * math.pi / 2048)
        return {'x': [[1, 0, 0], [0, c, -s], [0, s, c]], 'y': [[c, 0, s], [0, 1, 0], [-s, 0, c]], 'z': [[c, -s, 0], [s, c, 0], [0, 0, 1]]}[axis]

    def product(a, b):
        return [[sum(a[row][k] * b[k][column] for k in range(3)) for column in range(3)] for row in range(3)]

    expected = product(product(reference('x', 300), reference('y', 700)), reference('z', -500))
    assert all(abs(probe[row * 3 + column] / 4096 - expected[row][column]) < 0.002 for row in range(3) for column in range(3)), '8003f738 is Rx.Ry.Rz.'

    def random_matrix(kind):
        if kind == 0:
            values = rotation(word(), word(), word())
        elif kind == 1:
            values = [generator.randint(-0x1800, 0x1800) for _ in range(9)]
        else:
            values = [word() for _ in range(9)]
        limit = generator.choice((0x8000, 0x100000, 0x10000000))
        return values + [generator.randint(-limit, limit) for _ in range(3)]

    compositions, scales, applications, normals = [], [], [], []
    for index in range(count):
        parent, local = random_matrix(index % 3), random_matrix(index // 3 % 3)
        put_matrix(ARGS, parent)
        put_matrix(ARGS + 0x20, local)
        call(COMP_MATRIX, ARGS, ARGS + 0x20, ARGS + 0x40)
        composed = matrix_at(ARGS + 0x40)
        call(MUL_MATRIX, ARGS, ARGS + 0x20, ARGS + 0x60)
        assert peek(ARGS + 0x60, '9h') == composed[:9], 'MulMatrix0 and CompMatrix share their rotation product.'
        compositions.append(parent + local + composed)
    put_matrix(ARGS, rotation(100, 200, 300) + [10, 20, 30])
    put_matrix(ARGS + 0x20, rotation(-700, 50, 900) + [1000, -2000, 3000])
    call(COMP_MATRIX, ARGS, ARGS + 0x20, ARGS + 0x40)
    probe = matrix_at(ARGS + 0x40)
    expected = product(product(product(reference('x', 100), reference('y', 200)), reference('z', 300)), product(product(reference('x', -700), reference('y', 50)), reference('z', 900)))
    assert all(abs(probe[row * 3 + column] / 4096 - expected[row][column]) < 0.004 for row in range(3) for column in range(3)), 'The modelled MVMVA disagrees with a matrix product.'
    for index in range(count // 2):
        matrix = random_matrix(index % 3)[:9]
        factors = [generator.choice((0xc0, 0xd9, 0x1000, generator.randint(0, 0x1000), word())) for _ in range(3)]
        poke(ARGS, '9h', *matrix)
        poke(ARGS + 0x20, '3h', *factors)
        call(SCALE, ARGS, ARGS + 0x20)
        scales.append(matrix + factors + peek(ARGS, '9h'))
    for index in range(count):
        matrix = random_matrix(index % 3)[:9]
        vector = [wide() for _ in range(3)]
        poke(ARGS, '9h', *matrix)
        poke(ARGS + 0x20, '3i', *vector)
        call(APPLY_MATRIX, ARGS, ARGS + 0x20, ARGS + 0x30)
        applied = peek(ARGS + 0x30, '3i')
        # 8004998c is the same arithmetic on the matrix last loaded by 80049efc; check it on the transpose 8004a8ec builds.
        call(TRANSPOSE, ARGS, ARGS + 0x40)
        transposed = peek(ARGS + 0x40, '9h')
        assert transposed == [matrix[column * 3 + row] for row in range(3) for column in range(3)]
        call(0x80049efc, ARGS + 0x40)
        call(0x8004998c, ARGS + 0x20, ARGS + 0x50)
        poke(ARGS + 0x60, '9h', *transposed)
        call(APPLY_MATRIX, ARGS + 0x60, ARGS + 0x20, ARGS + 0x70)
        assert peek(ARGS + 0x50, '3i') == peek(ARGS + 0x70, '3i'), 'ApplyRotMatrixLV and ApplyMatrixLV differ.'
        applications.append(matrix + vector + applied)
    while len(normals) < count:
        limit = generator.choice((8, 0x100, 0x4000, 26000))
        vector = [generator.randint(-limit, limit) for _ in range(3)]
        if len(normals) == 0:
            vector = [0, 0, 0]
        # 80048dd8 adds the squares with a trapping add; stay below the trap.
        if squares(*vector) >= 0x80000000 or sum(s16(value) ** 2 for value in vector) >= 0x80000000:
            continue
        poke(ARGS, '3i', *vector)
        poke(ARGS + 0x10, '4h', 0, 0, 0, 0)
        call(VECTOR_NORMAL, ARGS, ARGS + 0x10)
        normal = peek(ARGS + 0x10, '3h')
        if sum(value * value for value in vector) >= 0x10000:
            assert abs(math.sqrt(sum(value * value for value in normal)) - 4096) < 80, 'The modelled normalization is not unit length.'
        normals.append(vector + normal)

    # Node traversal 8008a7e0 on a synthetic tree: a scene node carrying the view matrix, the type-2 root, one type-0 node per bone.
    def pose(scale, root_rotation, bones):
        size = 0xa0 * (len(bones) + 2)
        retail.cpu.mem_write(NODES & PHYSICAL, bytes(size))
        retail.cpu.mem_write(PAYLOAD & PHYSICAL, bytes(0x20))
        scene, root = NODES, NODES + 0xa0
        put_matrix(scene + 0xc, rotation(word(), word(), word()) + [generator.randint(-0x4000, 0x4000) for _ in range(3)])
        poke(root, '2I', 2, PAYLOAD)
        poke(PAYLOAD + 0x10, '3h', *scale)
        poke(root + 0x44, '3h', *root_rotation)
        poke(root + 0x34, '3i', *[generator.randint(0, 0x7f00) for _ in range(3)])
        poke(root + 0x8c, 'I', scene)
        poke(RENDER_ORIGIN, '3i', *[generator.randint(0, 0x7f00) for _ in range(3)])
        poke(PARENT_LIGHT, 'I', 0)
        for index, (parent, rx, ry, rz, tx, ty, tz) in enumerate(bones):
            node = root + 0xa0 * (index + 1)
            poke(node + 0x2c, '3h', tx, ty, tz)
            poke(node + 0x44, '3h', rx, ry, rz)
            call(ATTACH, root + 0xa0 * (parent + 1), node)
        call(TRAVERSE, root, count=4000000)
        assert retail.finished
        return dict(scale=list(scale), rotation=list(root_rotation), bones=[list(bone) for bone in bones],
                    root=matrix_at(root + 0x4c), world=[matrix_at(root + 0xa0 * (index + 1) + 0x4c) for index in range(len(bones))])

    poses, real_bones = [], 0
    for index in range(300):
        bones = [[generator.randint(-1, bone - 1)] + [word() for _ in range(6)] for bone in range(generator.randint(1, 40))]
        scale = [generator.choice((0xc0, 0x1000, generator.randint(1, 0x1000), word())) for _ in range(3)] if index % 4 else [0x1000] * 3
        poses.append(pose(scale, [word() for _ in range(3)], bones))
    for gear, data in enumerate(gears):
        container = gear_container(data)
        rest = container['bones']
        assert all(bone['parent'] < index for index, bone in enumerate(rest)), 'A Battling bone precedes its parent.'
        factor = struct.unpack_from('<H', data, container['parameters'] + 0x20)[0]
        frames = [None]
        for slot in (0, generator.randrange(48), generator.randrange(48)):
            motion = container['motions'][slot]
            frames += [(motion, 0), (motion, generator.randrange(motion['frames'])), (motion, motion['frames'] - 1)]
        for frame in frames:
            bones = [[bone['parent']] + bone['rotation'] + bone['translation'] for bone in rest]
            if frame:
                motion, tick = frame
                for channels, pick in ((motion['constants'], lambda value: value), (motion['tracks'], lambda value: value[tick])):
                    for (bone, channel), value in channels.items():
                        bones[bone][1 + ('rotation_x', 'rotation_y', 'rotation_z', 'translation_x', 'translation_y', 'translation_z').index(channel)] = pick(value)
            poses.append(pose([factor] * 3, [0, word(), 0], bones))
            real_bones += len(bones)

    # Terrain: the load loop, the surface word, the height query, the wall slide.
    def load_terrain(cells):
        poke(TERRAIN, f'{len(cells)}I', *cells)
        poke(TERRAIN + 0x10000, '8I', *[0] * 8)
        poke(TERRAIN_POINTER, 'I', TERRAIN)
        call(TERRAIN_LOAD, TERRAIN, 0, count=0x4000 * 16, until=TERRAIN_LOAD_END)
        assert retail.finished
        return peek(TERRAIN, '16384I')

    noise = [generator.getrandbits(32) for _ in range(0x4000)]
    loads = dict(cells=noise, loaded=load_terrain(noise))

    def height(position, adjusted):
        poke(ARGS, '3i', *position)
        result = call(HEIGHT, ARGS, adjusted)
        normal = peek(PLANE_NORMAL, '3h')
        # 8002db84 leaves its unnormalized Y where 800828f8 later reads a word it never writes.
        stale = peek(WALL_STALE_Y, 'i')[0]
        assert normal[1] != 0 and retail.finished, 'A terrain plane has no height.'
        poke(ARGS, '3i', *position)
        return result, stale, (call(SURFACE, ARGS) >> 24) & 3

    def wall(position, delta, radius, stale=None):
        poke(ARGS, '3i', *position)
        poke(ARGS + 0x10, '3i', *delta)
        if stale is not None:
            poke(WALL_STALE_Y, 'i', stale)
        retail.wall_rounds = 0
        call(WALL, ARGS, ARGS + 0x10, radius, count=400000)
        return peek(ARGS + 0x10, '3i'), retail.wall_rounds, retail.finished

    def near_wall(radius):
        angle, reach = generator.random() * 2 * math.pi, radius + generator.randint(-0x300, 0x80)
        return [0x3f80 + round(math.cos(angle) * reach), generator.randint(-1300, 200), 0x3f80 + round(math.sin(angle) * reach)]

    terrains = []
    real = list(struct.unpack_from('<16384I', terrain_file, 0))
    synthetic = [(generator.randint(-1024, 1024) & 0xffff) | generator.getrandbits(8) << 16 | generator.randrange(4) << 24 | generator.getrandbits(4) << 28 for _ in range(0x4000)]
    slides = 0
    for cells, samples in ((real, count), (synthetic, count // 2)):
        loaded = load_terrain(cells)
        heights, grounded = [], []
        corners = [(x, z) for x in (0, 0x100, 0x1ff, 0x3f80, 0x7e00, 0x7eff) for z in (0, 0xff, 0x100, 0x3f80, 0x7e00, 0x7eff)] + [(-1, 0x100), (-0x100, 0x3f80), (0x7f00, 0x200), (0x7fff, 0x7d00)]
        for index in range(samples):
            if index < len(corners):
                x, z = corners[index]
            elif index % 5 == 0:
                x, z = generator.randrange(0x7f) << 8 | generator.choice((0, 1, 0x80, 0xff)), generator.randrange(0x7f) << 8 | generator.choice((0, 1, 0x80, 0xff))
            else:
                x, z = generator.randint(0, 0x7eff), generator.randint(0, 0x7eff)
            position, adjusted = [x, generator.choice((0, generator.randint(-2000, 300), generator.randint(-0x100000, 0x100000))), z], generator.randint(0, 1)
            result, stale, surface = height(position, adjusted)
            heights.append(position + [adjusted, result, stale, surface])
        # The fighter step 80078d20: height query with the class adjustment, then the wall slide in the same frame depth.
        for index in range(samples // 4):
            position, delta = near_wall(0x3e80), [generator.randint(-0x180, 0x180), generator.randint(-0x100, 0x100), generator.randint(-0x180, 0x180)]
            result, stale, surface = height(position, 1)
            moved, rounds, finished = wall(position, delta, 0x3e80)
            assert finished
            slides += rounds > 0
            grounded.append(position + delta + [result, stale] + moved + [rounds])
        terrains.append(dict(cells=cells, loaded=loaded, heights=heights, grounded=grounded))
    assert sorted({(cell >> 24) & 3 for cell in real}) == [0, 1, 2, 3] and min(s16(cell) for cell in real) == -103 and max(s16(cell) for cell in real) == 15

    walls, endless = [], 0
    while len(walls) < count:
        kind = generator.randrange(8)
        radius = generator.choice((0x3e80, 0x3e80, 0x3a00, 0x3d00)) if kind else generator.randint(0x800, 0x7000)
        position = near_wall(radius) if kind < 7 else [generator.randint(-0x8000, 0x10000), generator.randint(-2000, 300), generator.randint(-0x8000, 0x10000)]
        reach = generator.choice((0x40, 0x180, 0x180, 0x1000))
        delta = [generator.randint(-reach, reach) for _ in range(3)]
        stale = generator.choice((0, 256, -256, generator.randint(-300, 300), generator.randint(-4000, 4000)))
        vector = [position[0] + delta[0] - 0x3f80, stale, position[2] + delta[2] - 0x3f80]
        if sum(s16(value) ** 2 for value in vector) >= 0x80000000:
            continue
        moved, rounds, finished = wall(position, delta, radius, stale)
        if not finished:
            # Only radii the program never passes can leave the shrink loop without progress.
            assert radius not in (0x3e80, 0x3a00, 0x3d00)
            endless += 1
            continue
        slides += rounds > 0
        walls.append(position + delta + [radius, stale] + moved + [rounds])
    most_rounds = max(case[-1] for case in walls)

    # The angle step and the generator it consults on an exact half turn.
    def approach(current, target, step, seed):
        poke(SEED, 'I', seed)
        result = call(APPROACH, current, target, step)
        return [current, target, step, seed, result, peek(SEED, 'I')[0]]

    approaches = []
    for index in range(count):
        current, step, seed = word(), generator.choice((0x100, 0x100, 0x40, generator.randint(0, 0x800), word())), generator.getrandbits(32)
        target = current + 0x800 + generator.choice((0, 0x1000, -0x2000)) if index % 8 == 0 else current if index % 97 == 0 else word()
        if index % 11 == 0:
            current, target, step = wide(), wide(), wide()
        approaches.append(approach(current, target, step, seed))
    assert any(case[3] != case[5] for case in approaches) and any(case[3] == case[5] for case in approaches)
    randoms = []
    for index in range(count // 4):
        seed = (0, 1, 0xffffffff, 0x80000000)[index] if index < 4 else generator.getrandbits(32)
        poke(SEED, 'I', seed)
        randoms.append([seed, call(RAND), peek(SEED, 'I')[0]])
    poke(SEED, 'I', 1)
    chain = [call(RAND) for _ in range(2000)]

    args.export_cases.parent.mkdir(parents=True, exist_ok=True)
    args.export_cases.write_text(json.dumps(dict(
        sine=sine, root=root, inverse_root=inverse_root, octant=octant, trig=trig, arctangents=arctangents, roots=roots, lengths=lengths,
        distances=distances, rotations=rotations, compositions=compositions, scales=scales, applications=applications, normals=normals,
        poses=poses, loads=loads, terrains=terrains, walls=walls, approaches=approaches, randoms=randoms, chain=chain), separators=(',', ':')))
    print(f'XENO_BATTLING_MATH_RETAIL_EXPORT trig={len(trig)} arctangents={len(arctangents)} roots={len(roots)} lengths={len(lengths)} distances={len(distances)} '
          f'rotations={len(rotations)} compositions={len(compositions)} scales={len(scales)} applications={len(applications)} normals={len(normals)} '
          f'poses={len(poses)} pose_bones={sum(len(case["bones"]) for case in poses)} gear_bones={real_bones} load_cells={len(noise) + sum(len(terrain["cells"]) for terrain in terrains)} '
          f'heights={sum(len(terrain["heights"]) for terrain in terrains)} grounded_slides={sum(len(terrain["grounded"]) for terrain in terrains)} walls={len(walls)} '
          f'slid={slides} most_wall_rounds={most_rounds} endless_foreign_radius={endless} approaches={len(approaches)} randoms={len(randoms)} chain={len(chain)} '
          f'modelled_gte_steps={retail.gte_steps}')


if __name__ == '__main__':
    main()
