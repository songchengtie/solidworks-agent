"""Missing or mismatched exit evidence is never a successful settings audit."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from snapshot import settings_restored


class SessionReadback(unittest.TestCase):
    def setUp(self):
        self.session = dict(option_ids=[10, 119, 372, 446], options_before=[True, True, False, True],
                            options_after=[True, True, False, True])

    def test_disabled_or_missing_addin_needs_positive_readback(self):
        for value in (0, -1, 1):
            data = dict(self.session, addin=dict(action="unchanged", before=value))
            self.assertFalse(settings_restored(data))
            data["addin"].update(after_exit=value, restored=value)
            self.assertTrue(settings_restored(data))
            data["addin"].update(pending_exit=True)
            self.assertFalse(settings_restored(data))

    def test_mismatch_and_legacy_evidence(self):
        session = dict(self.session, addin=dict(action="skip_startup", before=1, after_exit=1, restored=1))
        self.assertTrue(settings_restored(session))
        self.assertFalse(settings_restored(dict(session, options_after=[True, True, False, False])))
        self.assertFalse(settings_restored(dict(session, addin=dict(before=1, after_exit=0, restored=1))))
        self.assertFalse(settings_restored(dict(session, option_ids=[10, 119, 372, 99])))
        old = dict(addin=session["addin"], options_before=[True, True, False], options_after=[True, True, False])
        self.assertTrue(settings_restored(old))
        self.assertFalse(settings_restored(dict(old, options_before=[], options_after=[])))
        self.assertFalse(settings_restored(dict(old, addin=dict(before=None, restored=None, after_exit=None))))


if __name__ == "__main__":
    unittest.main()
