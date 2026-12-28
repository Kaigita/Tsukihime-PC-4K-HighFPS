"""The movie reference may remove only final packet padding, never valid PCM."""
from __future__ import annotations

import hashlib
import io
import struct

import pytest

from oracle.audio import _movie_pcm_digest


class Fragmented(io.BytesIO):
    def read(self, size: int | None = -1) -> bytes:
        return super().read(13 if size is None or size < 0 else min(size, 13))


@pytest.mark.parametrize("padding", [0, 1, 259, 768, 1023])
def test_movie_pcm_uses_only_valid_stereo_frames(padding: int) -> None:
    data = struct.pack("<ff", 0.125, -0.5) * 21
    tail = struct.pack("<ff", 1.0, 1.0) * padding
    result = _movie_pcm_digest(Fragmented(data + tail), 21)
    assert result == {"sha1": hashlib.sha1(data).hexdigest(), "peak": "0.5",
                      "samples_per_channel": 21, "padding_samples": padding}


@pytest.mark.parametrize(("length", "samples"), [(8, 0), (8, -1), (8, 2), (15, 1), (8 * 1025, 1)])
def test_movie_pcm_rejects_incomplete_or_extra_audio(length: int, samples: int) -> None:
    with pytest.raises(ValueError):
        _movie_pcm_digest(io.BytesIO(bytes(length)), samples)
