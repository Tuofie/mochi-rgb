"""Short-lived effect tests. Uses the regular device loop without saving any settings."""
import time
from dataclasses import dataclass, field


@dataclass
class Probe:
    run: int
    effect: str
    started: float
    ends: float
    brightness: int = 35
    samples: int = 0
    submissions: int = 0
    error: str = ""
    path: str = ""
    changed: bool = False
    lit: bool = False
    first: tuple | None = field(default=None, repr=False)
    transport: dict = field(default_factory=dict)

    def settings(self, saved, name):
        # The test always has valid contrasting colors, even when the saved effect is off or overrides a zone.
        return {**saved, "power": True, "color": "#AD76DA", "color2": "#367DC4",
                "speed": 1.0, "brightness": self.brightness, "case_brightness": self.brightness,
                "disabled": (), "tune": {name: {"effect": self.effect}}}

    def record(self, frame, sent, path):
        self.samples += 1
        self.submissions += int(sent)
        self.path = path
        self.lit |= any(any(color) for color in frame)
        if self.first is None:
            self.first = tuple(frame)
        elif not self.changed:
            self.changed = tuple(frame) != self.first

    def summary(self):
        return {"run": self.run, "effect": self.effect, "brightness": self.brightness, "active": time.monotonic() < self.ends,
                "samples": self.samples, "submissions": self.submissions, "driver_error": self.error,
                "path": self.path, "preview_changes": self.changed, "preview_lit": self.lit,
                "transport": dict(self.transport)}
