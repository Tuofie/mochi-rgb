"""In-memory delivery observations. The service owns synchronization with its state lock."""

from collections import deque
from dataclasses import dataclass
import time


@dataclass
class Retry:
    requested_at: float
    state: str = "queued"
    token: int | None = None
    deadline: float = 0


@dataclass
class Observation:
    adapter: object
    last_success: float | None = None
    last_error: float | None = None
    retry: Retry | None = None

    def success(self):
        now = time.time()
        if self.last_success is None or now - self.last_success >= 10 or (
            self.last_error is not None and self.last_error >= self.last_success
        ):
            self.last_success = now

    def failure(self):
        now = time.time()
        if self.last_error is None or now - self.last_error >= 10 or (
            self.last_success is not None and self.last_success >= self.last_error
        ):
            self.last_error = now


class Monitor:
    def __init__(self):
        self.records = {}
        self.history = deque(maxlen=40)

    def observation(self, dev):
        previous = self.records.get(dev.name)
        if previous is None or previous.adapter is not dev:
            previous = self.records[dev.name] = Observation(dev)
        return previous

    def request(self, dev):
        row = self.observation(dev)
        now = time.monotonic()
        if row.retry is not None and now - row.retry.requested_at < 2:
            return False
        if row.retry is not None and row.retry.state in ("queued", "retrying", "awaiting_transport"):
            return False
        row.retry = Retry(now)
        self.add(dev, "queued", "Retry queued for the current look.")
        return True

    def add(self, dev, status, message):
        self.history.appendleft({"device": dev.name, "at": time.time(), "status": status, "message": message})

    def finish(self, row, error):
        row.retry.state = "failed" if error else "sent"
        self.add(row.adapter, row.retry.state, error or "Current look accepted by the lighting transport.")

    def follow_transport(self, row, reads):
        pending = row.retry
        if pending is None or pending.state != "awaiting_transport":
            return
        fresh = [reading[1] for reading in reads if reading is not None and reading[0] == pending.token]
        error = next((write[2] for write in fresh if write[2]), None)
        if error or fresh and len(fresh) == len(reads):
            self.finish(row, error)
        elif time.monotonic() >= pending.deadline:
            self.finish(row, "The lighting worker did not report a fresh delivery.")

    def row(self, dev, error, paused, transport=None):
        observed = self.observation(dev)
        last_success, last_error = observed.last_success, observed.last_error
        if transport is not None:
            wall, monotonic = time.time(), time.monotonic()
            for sent in transport:
                if sent is None:
                    continue
                _, when, failure = sent
                stamp = wall - max(0.0, monotonic - when)
                if failure:
                    error = error or failure
                    last_error = max(last_error or stamp, stamp)
                else:
                    last_success = max(last_success or stamp, stamp)
        active = observed.retry.state if observed.retry else None
        if active == "queued":
            status, message = "queued", "Retry queued. Waiting for normal lighting control."
        elif active == "retrying":
            status, message = "retrying", "Retrying the current look."
        elif active == "awaiting_transport":
            status, message = "awaiting_transport", "Waiting for the lighting worker to report delivery."
        elif paused:
            status, message = "paused", "System lighting is paused."
        elif error:
            status, message = "attention", error
        elif last_success is None:
            status, message = "idle", "No lighting delivery has been observed yet."
        else:
            status, message = "ready", "The lighting transport accepted its last update."
        actions = [] if paused or active in ("queued", "retrying", "awaiting_transport") else ["recover"]
        return {"name": dev.name, "kind": dev.kind, "status": status, "message": message, "last_success": last_success,
                "last_error": last_error, "actions": actions}
