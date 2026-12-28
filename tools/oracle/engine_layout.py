"""Rebuild 601 local layout references using the game's Text_Layout in Unicorn.

The upstream scratch harness, line IDs and its frozen JSON are not distributed.
Use the documented sampling strategy (docs/formats/textbox.md 10.4) with an
explicit new selection of special cases. No output of either layout model is
an input to the reference. The generated file is private game-derived data.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import struct
from pathlib import Path
from typing import Any, Iterator

from tsuki import PROJECT_ROOT, game_dir
from tsuki.misc_adv_system_state_emu import AdvEmu, HEAP, HEAP_SIZE, SCRATCH, STACK, STACK_SIZE, TEXT_LEN, TEXT_OFF
from tsuki.misc_audio_runtime_semantics_vex import VexCpu
from tsuki.text import ScriptText

from .revisions import BACKPORT, OFFICIAL

GOLDEN = PROJECT_ROOT / "samples" / "textbox" / "engine_layout_golden.json"
BLOCK = 4
HEADER = 0x177A210 + 0x190 * BLOCK
RECORD = struct.Struct("<Q9H2x4I4x")
KNOWN = {OFFICIAL, BACKPORT}


class LayoutEmu(AdvEmu):
    """Only guest memory is used. No native execution or writes to the game."""

    def __init__(self, eboot: Path) -> None:
        from unicorn import UC_HOOK_INSN_INVALID
        super().__init__(eboot)
        self.digest = hashlib.sha256(self.image).hexdigest()
        if self.digest not in KNOWN:
            raise ValueError("Unsupported eboot for the fixed-address layout harness")
        # Text_Layout, width/window/language predicates and glyph lookup.
        self.patch_vex(0xC6C20, 0xC8E30)
        self.patch_vex(0x10810, 0x125D0)
        self.cpu = VexCpu(self.uc)
        self.cpu.code = self.image[TEXT_OFF:TEXT_OFF + TEXT_LEN]
        self.uc.hook_add(UC_HOOK_INSN_INVALID, self._vector)

    def _vector(self, uc: Any, _data: object) -> bool:
        pc = self.r("rip")
        if pc not in self.patched:
            raise RuntimeError(f"Unexpected instruction at {pc:#x}")
        cpu = self.cpu
        ins: Any = cpu.decode(pc)
        if ins.mnemonic == "vpmovzxbw":
            v = cpu.read(ins, 1, 8)
            cpu.write(ins, 0, sum(((v >> (8 * i)) & 255) << (16 * i) for i in range(8)))
        elif ins.mnemonic == "vpmullw":
            a, b = cpu.read(ins, 1), cpu.read(ins, 2)
            cpu.write(ins, 0, sum((((a >> k) * (b >> k)) & 65535) << k for k in range(0, 128, 16)))
        else:
            cpu.execute(pc)
        self.w("rip", pc + ins.size)
        return True

    def _plt(self, uc: object, addr: int, size: int, data: object) -> None:
        if addr == 0x173670:  # memalign
            align, length = self.r("rdi"), self.r("rsi")
            if align != 16 or not 0 < length <= HEAP_SIZE:
                raise ValueError("Unexpected layout allocation")
            start = (self._heap + 15) & ~15
            self._heap = start + length
            if self._heap > HEAP + HEAP_SIZE:
                raise MemoryError("Layout heap exhausted")
            self.wr(start, b"\xcd" * length)
            self._return(start)
        elif addr == 0x173610:  # strncmp for inline tags
            n = self.r("rdx")
            if n > 4096:
                raise ValueError("Unexpected tag length")
            a, b = (self.rd(self.r(reg), n).split(b"\0", 1)[0] for reg in ("rdi", "rsi"))
            self._return(((a > b) - (a < b)) & 0xFFFFFFFF)
        else:
            super()._plt(uc, addr, size, data)

    def layout(self, text: bytes, lang: int, index: int, bubble: bool) -> dict[str, Any]:
        window, flags = (5, 1 << 20) if bubble else (0, 0)
        if len(text) > 8192:
            raise ValueError("Unexpected script line length")
        self._heap = HEAP
        self.wr(SCRATCH, text + bytes(32))
        self.wr(HEADER, bytes(0x190))
        self.wr(0x178BE30 + BLOCK * 4, bytes(4))
        self.wr(0x178BE20, bytes(4))
        self.wr(0x66C59C, struct.pack("<H", lang))
        self.wr(0x164B1D0 + 2 * 1105, struct.pack("<H", window))
        self.wr(0x164B1D0 + 2 * 1109, bytes(2))
        scale = int.from_bytes(struct.pack("<f", 0.74), "little")
        self.w("xmm0", scale)
        self.w("xmm1", scale)
        self.wr(STACK + STACK_SIZE - 0x2000 + 8, struct.pack("<QQ", 0xFFFF, flags))
        n = self.call(0xC6C20, BLOCK, SCRATCH, 474, 220, 0, 9)
        lines = self.u16(HEADER + 0x14)
        if not 0 <= n <= 1200 or n != self.u16(HEADER) or not 0 <= lines <= 32:
            raise ValueError(f"Bad layout header: {lang}#{index} {n=} {lines=}")
        records = []
        if n:
            ptr = self.u64(HEADER + 0x180)
            if not HEAP <= ptr <= self._heap - n * RECORD.size:
                raise ValueError("Invalid layout record pointer")
            for i, record in enumerate(RECORD.iter_unpack(self.rd(ptr, RECORD.size * n))):
                if record[0] & 1:
                    records.append([i, *record])
        return dict(lang=lang, id=index, flags=flags, window=window, n=n, nlines=lines,
                    line_width=list(struct.unpack("<32I", self.rd(HEADER + 0x80, 128))),
                    line_height=list(struct.unpack("<32I", self.rd(HEADER + 0x100, 128))),
                    records=records)


def selection(st: ScriptText) -> Iterator[tuple[int, int, bool]]:
    """480 regular lines, 40 markup/dash lines, one empty line and 80 bubbles."""
    for lang in range(4):
        table = st.table(lang)
        if table.count != 43_969:
            raise ValueError("Unexpected line count")
        used = set(range(0, table.count, 367))
        for k in sorted(used):
            yield lang, k, False
        for marker, take in [(b"<", 3), (b"[", 3), (b"@", 2), (("─" if lang == 3 else "―").encode(), 2)]:
            ids = [k for k in range(table.count) if k not in used and marker in table.line_bytes(k)]
            if len(ids) < take:
                raise ValueError("Missing layout marker")
            for i in range(take):
                k = ids[i * len(ids) // take]
                used.add(k)
                yield lang, k, False
        if lang == 1:
            yield lang, next(k for k in range(table.count) if k not in used and not table.line_bytes(k)), False
        for i in range(20):
            yield lang, (2 * i + 1) * table.count // 40, True


def generate(game: Path, output: Path = GOLDEN) -> None:
    if output.exists():
        raise FileExistsError(f"Refusing to replace existing references: {output}")
    emu = LayoutEmu(game / "eboot.bin")
    script = game / "image" / "script_text.mrg"
    digest = hashlib.sha256(script.read_bytes()).hexdigest()
    st = ScriptText(script)
    ids = list(selection(st))
    if len(set(ids)) != 601 or len(ids) != 601:
        raise ValueError("Expected 601 distinct layout cases")
    cases = [emu.layout(st.table(lang).line_bytes(k), lang, k, bubble) for lang, k, bubble in ids]
    if hashlib.sha256(script.read_bytes()).hexdigest() != digest:
        raise ValueError("Script text changed during the export")
    result = dict(generator="engine_layout/v1", eboot_sha256=emu.digest, script_sha256=digest, cases=cases)
    output.parent.mkdir(parents=True, exist_ok=True)
    with output.open("x", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(result, separators=(",", ":")) + "\n")
    print(f"{len(cases)} emulated layouts -> {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=game_dir())
    args = parser.parse_args()
    if not args.game:
        parser.error("Specify --game or TSUKI_GAME_DIR.")
    generate(args.game)
