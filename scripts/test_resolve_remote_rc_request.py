import unittest
from unittest.mock import patch
from resolve_remote_rc_request import resolve, REQUEST

SHA = "a" * 40
BEFORE = "b" * 40
TAG = "remote-v1.7-rc.1"


class ResolveTests(unittest.TestCase):
    def test_manual_exact_revision(self):
        self.assertEqual(resolve("workflow_dispatch", "refs/heads/master", SHA, "", TAG, SHA), (TAG, SHA))
        with self.assertRaises(ValueError):
            resolve("workflow_dispatch", "refs/heads/master", SHA, "", TAG, BEFORE)

    def test_integrated_stable_version(self):
        for tag in ("v.2.0.0", "v.2.0.1", "v.2.1.0"):
            with self.subTest(tag=tag):
                self.assertEqual(
                    resolve("workflow_dispatch", "refs/heads/master", SHA, "", tag, SHA),
                    (tag, SHA),
                )

    def test_non_master_and_empty(self):
        self.assertIsNone(resolve("push", "refs/heads/feature", SHA, BEFORE, "", ""))
        self.assertIsNone(resolve("workflow_dispatch", "refs/heads/master", SHA, "", "", ""))
        self.assertIsNone(resolve("pull_request", "refs/heads/master", SHA, BEFORE, "", ""))

    @patch("resolve_remote_rc_request.Path.is_file", return_value=True)
    @patch("resolve_remote_rc_request.Path.read_text", return_value='{"tag":"remote-v1.7-rc.1"}')
    @patch("resolve_remote_rc_request.subprocess.check_output")
    def test_push_only_changed_request(self, diff, _read, _exists):
        diff.return_value = REQUEST + "\n"
        self.assertEqual(resolve("push", "refs/heads/master", SHA, BEFORE, "", ""), (TAG, SHA))
        diff.return_value = ""
        self.assertIsNone(resolve("push", "refs/heads/master", SHA, BEFORE, "", ""))

    def test_bad_tag(self):
        with self.assertRaises(ValueError):
            resolve("workflow_dispatch", "refs/heads/master", SHA, "", "v1.7", SHA)
