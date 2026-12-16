"""Tests for the Python worker's process lifecycle."""
from pathlib import Path
import signal
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from wellsite_autopilot_worker import main as worker  # noqa: E402


class WorkerLifecycleTests(unittest.TestCase):
    def setUp(self):
        self.saved = {sig: signal.getsignal(sig) for sig in (signal.SIGINT, signal.SIGTERM)}
        worker._STOP.clear()

    def tearDown(self):
        for sig, handler in self.saved.items():
            signal.signal(sig, handler)
        worker._STOP.clear()

    def test_stop_signal_requests_a_clean_stop(self):
        worker._request_stop(signal.SIGTERM, None)
        self.assertTrue(worker._STOP.is_set())

    def test_main_handles_interrupt_and_terminate_and_returns_once_stopped(self):
        worker._STOP.set()
        with self.assertLogs("wellsite_autopilot_worker.main", level="INFO") as logs:
            worker.main()
        self.assertIs(signal.getsignal(signal.SIGINT), worker._request_stop)
        self.assertIs(signal.getsignal(signal.SIGTERM), worker._request_stop)
        self.assertIn("Worker started", "\n".join(logs.output))


if __name__ == "__main__":
    unittest.main()
