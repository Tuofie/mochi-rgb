"""Exercise Kraken LCD switching with a fake cooler and capture process."""
from pathlib import Path
import sys
import threading
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import engine
import kraken
import nzxt_fans


class Cooler:
    def __init__(self):
        self.frames = []
        self.new_frame = threading.Event()
        self.first_frame = threading.Event()

    def connect(self):
        pass

    def ring_channel(self):
        return 0

    def accessories(self):
        return {}

    def status(self):
        return {}

    def start_q565(self):
        self.frame_ms, self.steps = [], []

    def stop_stream(self):
        pass

    def q565_begin(self, frame):
        self.frames.append(frame)
        self.first_frame.set()
        if frame == b"new":
            self.new_frame.set()

    def q565_finish(self):
        pass

    def close(self):
        pass


class Capture:
    def __init__(self, url, worker):
        self.url, self.worker = url, worker
        self.latest = url.rsplit("/", 1)[-1].encode("ascii")
        self.seq, self.error = 1, None

    def start(self):
        pass

    def join(self, timeout):
        pass


def exercise(*, fail_old):
    worker = engine.KrakenWorker()
    cooler = Cooler()
    loads = []

    def capture(url, owner):
        instance = Capture(url, owner)
        loads.append(url)
        if fail_old and len(loads) == 1:
            owner.send("screen", "web", "http://fixture/new")
            instance.error = "first capture failed"
        return instance

    with (
        patch.object(kraken.Kraken, "find", return_value=[cooler]),
        patch.object(nzxt_fans.FanController, "find", return_value=[]),
        patch.object(engine.KrakenWorker, "_lights", return_value=None),
        patch.object(engine, "_wait_for_page", return_value=True),
        patch.object(engine, "_note", return_value=None),
        patch.object(engine, "Capturer", side_effect=capture),
    ):
        worker.send("screen", "web", "http://fixture/old")
        worker.start()
        try:
            if not fail_old:
                assert cooler.first_frame.wait(2), "The initial LCD image was never sent"
                worker.send("screen", "web", "http://fixture/new")
            assert cooler.new_frame.wait(5), "The new capture's first frame must reach the LCD"
            # Use a queue barrier so an older request queued behind the new one is processed.
            finished = threading.Event()
            cooler.set_brightness = lambda _value: finished.set()
            worker.send("brightness", 100)
            assert finished.wait(2), "The screen worker stopped draining commands"
            assert loads == ["http://fixture/old", "http://fixture/new"], loads
            assert worker.screen == ("web", "http://fixture/new"), worker.screen
            assert worker.screen_delivery and worker.screen_delivery[0] is worker.screen
            assert worker.error == "", "A successful frame should clear the old capture error"
        finally:
            worker.send("stop")
            worker.join(3)
        assert not worker.is_alive()


exercise(fail_old=True)
exercise(fail_old=False)
print("Kraken LCD switching sends the first fresh frame and ignores stale retry commands.")

if "--browser" in sys.argv:
    import screen
    import time

    def title(renderer):
        for _ in range(40):
            value = renderer.ws.call("Runtime.evaluate", expression="document.title").get("result", {}).get("value")
            if value:
                return value
            time.sleep(.05)
        raise AssertionError("Isolated Chromium page did not finish navigating")

    first = screen.WebRenderer("data:text/html,<title>First fixture</title><h1>First fixture</h1>", size=320, port=0, profile=None)
    try:
        second = screen.WebRenderer("data:text/html,<title>Second fixture</title><h1>Second fixture</h1>",
                                    size=320, port=0, profile=None)
        try:
            assert first.profile != second.profile and first.port != second.port
            assert title(first) == "First fixture" and title(second) == "Second fixture"
            assert first.frame_q565() != second.frame_q565(), "The two renderers grabbed the same screen"
        finally:
            second.close()
        assert title(first) == "First fixture", "Closing the second renderer closed or changed the first page"
    finally:
        first.close()
    print("Two real isolated Edge sessions rendered their own LCD captures.")

    with patch.object(engine, "monitoring_data", return_value={}):
        owner = engine.KrakenWorker()
        capture = engine.Capturer("data:text/html,<title>Capture subprocess fixture</title>", owner)
        capture.start()
        try:
            for _ in range(100):
                if capture.seq > 0 or capture.error:
                    break
                time.sleep(.05)
            assert capture.latest and capture.preview, capture.error
        finally:
            capture.join(3)
        assert not capture.is_alive() and capture.proc.returncode == 0, capture.error
    print("Actual display subprocess sends a Q565 frame and closes cleanly when replaced.")
