"""Local health checks and bounded diagnostics history for the desktop app."""
from collections import deque
import threading
import time

import effects


CHECK_INTERVAL = 20
INVENTORY_INTERVAL = 120


def check(key, label, status, message):
    return {"id": key, "label": label, "status": status, "message": message}


def effect_check():
    """Smoke-test the effect catalog in memory, including small-device fallbacks."""
    names = dict.fromkeys([*effects.EFFECTS, *effects.VENDOR_EFFECTS])
    colors = (205, 105, 175), (45, 155, 215)
    failed = []
    for name in names:
        try:
            resolved = effects.resolve(name)
            for count in (1, 2, 24, 118):
                rendered = effects.for_device(resolved, count)
                if rendered not in effects.EFFECTS:
                    raise ValueError("Unknown renderer")
                for t, x in ((0.0, 0.0), (0.53, 0.43), (2.4, 1.0)):
                    rgb = effects.render(rendered, t, x, *colors, 1.0, 35, gamma=count != 2)
                    if len(rgb) != 3 or any(type(v) is not int or not 0 <= v <= 255 for v in rgb):
                        raise ValueError("Invalid RGB frame")
        except Exception:  # noqa: BLE001 - isolate a broken renderer from the rest of the catalog
            failed.append(name)
    if failed:
        return check("effects", "Effect renderer", "error", f"{len(failed)} effect entries failed the preview check. First: {failed[0]}.")
    return check("effects", "Effect renderer", "ok", f"{len(names)} effect entries passed the in-memory render check.")


class Monitor:
    def __init__(self, version, collect, discover, log):
        self.version = version
        self.collect = collect
        self.discover = discover
        self.log = log
        self._lock = threading.Lock()
        self._started = time.monotonic()
        self._checked_at = None
        self._last_scan_attempt = float("-inf")
        self._busy = None
        self._checks = []
        self._inventory = {"scan_at": None, "items": [], "sources": {}}
        self._inventory_error = False
        self._events = deque(maxlen=24)

    def start(self, stop):
        thread = threading.Thread(target=self._loop, args=(stop,), name="Mochi diagnostics", daemon=True)
        thread.start()
        return thread

    def _loop(self, stop):
        while not stop.is_set():
            with self._lock:
                scan_due = time.monotonic() - self._last_scan_attempt >= INVENTORY_INTERVAL
            self.run("discover" if scan_due else "check")
            stop.wait(CHECK_INTERVAL)

    def run(self, action, *, background=False):
        if action not in ("check", "discover"):
            raise ValueError("Choose a diagnostics action")
        with self._lock:
            if self._busy:
                return False
            self._busy = action
            if action == "discover":
                self._last_scan_attempt = time.monotonic()
        if background:
            try:
                threading.Thread(target=self._execute, args=(action,), name="Mochi diagnostic request", daemon=True).start()
            except RuntimeError:
                with self._lock:
                    self._busy = None
                raise
        else:
            self._execute(action)
        return True

    def _execute(self, action):
        try:
            if action == "discover":
                try:
                    inventory = {**self.discover(), "scan_at": time.time()}
                    with self._lock:
                        self._inventory = inventory
                        self._inventory_error = False
                except Exception:  # noqa: BLE001 - keep last known inventory through a transient failure
                    with self._lock:
                        self._inventory_error = True
            with self._lock:
                inventory = self._inventory
                scan_error = self._inventory_error
            checks = [effect_check(), self._inventory_check(inventory, scan_error)]
            try:
                checks.extend(self.collect())
            except Exception:  # noqa: BLE001 - retain the independent effects and inventory results
                checks.append(check("health", "App checks", "error", "Mochi could not complete the app health checks."))
            self._publish(checks)
        finally:
            with self._lock:
                self._busy = None

    @staticmethod
    def _inventory_check(inventory, failed):
        if failed:
            return check("inventory", "Hardware discovery", "warning", "The scan failed. The most recent results are kept below.")
        if inventory["scan_at"] is None:
            return check("inventory", "Hardware discovery", "pending", "Waiting for the first local hardware scan.")
        if any(status in ("partial", "failed") for status in inventory.get("sources", {}).values()):
            return check("inventory", "Hardware discovery", "warning", "Some inventory sources could not finish. See the source details below.")
        count = len(inventory["items"])
        return check("inventory", "Hardware discovery", "ok", f"{count} local hardware entries found.")

    def _publish(self, checks):
        now = time.time()
        changes = []
        with self._lock:
            previous = {item["id"]: item["status"] for item in self._checks}
            self._checks, self._checked_at = checks, now
            for item in checks:
                status = item["status"]
                before = previous.get(item["id"])
                if status == before:
                    continue
                if status in ("warning", "error"):
                    message = f"{item['label']} needs attention. {item['message']}"
                elif status == "ok" and before in ("warning", "error"):
                    message = f"{item['label']} recovered."
                else:
                    continue
                changes.append(message)
                self._events.appendleft({"at": now, "level": status, "message": message})
        for message in changes:
            self.log(f"diagnostics: {message}")

    def snapshot(self, devices, recoveries):
        with self._lock:
            checked = self._checked_at
            checks = list(self._checks)
            inventory = dict(self._inventory)
            busy = self._busy
            events = list(self._events)
        statuses = {row.get("status") for row in checks + devices}
        if "error" in statuses:
            status = "error"
        elif statuses.intersection(("warning", "attention")):
            status = "warning"
        elif checked is None or "pending" in statuses:
            status = "pending"
        else:
            status = "ok"
        return {"status": status, "checked_at": checked, "busy": busy, "checks": checks, "devices": devices,
                "inventory": inventory, "events": events, "recoveries": recoveries,
                "service": {"status": "ok", "version": self.version, "uptime": round(time.monotonic() - self._started),
                            "message": "Mochi RGB is responding."}}
