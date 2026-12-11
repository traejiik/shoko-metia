import unittest

from scripts.feed import merge


class FeedTests(unittest.TestCase):
    def test_replay_preserves_newer_history_and_is_idempotent(self):
        older = dict(tag="v1.0.0", version="1.0.0", archives=[{"runtime": "any"}])
        newer = dict(older, tag="v2.0.0", version="2.0.0")
        feed = {"id": "metia", "releases": [newer]}
        for _ in range(2):
            merge(feed, {"id": "metia", "releases": [older]}, older["tag"])
        self.assertEqual(feed["releases"], [newer, older])

    def test_replaying_preview_preserves_stable(self):
        stable = dict(tag="v1.0.0", version="1.0.0", channel="Stable", archives=["any"])
        preview = dict(stable, tag="v1.0.0-rc.1", channel="Dev")
        feed = {"id": "metia", "releases": [stable]}
        merge(feed, {"id": "metia", "releases": [preview]}, preview["tag"])
        self.assertEqual(feed["releases"], [stable])

    def test_rejects_unrelated_or_missing_release(self):
        feed = {"id": "metia", "releases": []}
        for published in (feed, dict(feed, id="other")):
            with self.assertRaises(ValueError):
                merge(feed, published, "v1.0.0")
