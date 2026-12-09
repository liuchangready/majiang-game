"""Regression tests for complete half-match rank targets."""
import copy
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from dataset_reader import DatasetValidationError, PpoTransition
from hanchan_ppo import RANK_REWARDS, build_rank_trajectories, load_hanchan_matches


class HanchanPpoTests(unittest.TestCase):
    def setUp(self):
        match_id, group = "hc-0001", "hanchan-test"
        self.first, self.last = f"{match_id}-r1", f"{match_id}-r2"
        start = [25000] * 4
        after_first = [27000, 24000, 25000, 23000]
        after_last = [27000, 34000, 15000, 23000]
        self.sidecar = {
            "episodes": [
                {"episode_id": eid, "room_id": eid, "group_id": group}
                for eid in (self.first, self.last)
            ],
            "hanchan_matches": [{
                "match_id": match_id, "group_id": group, "finish_reason": "NormalCompletion",
                "hands": [
                    {"episode_id": self.first, "ordinal": 1, "starting_scores": start,
                     "starting_riichi_sticks": 0, "final_scores": after_first, "remaining_riichi_sticks": 1},
                    {"episode_id": self.last, "ordinal": 2, "starting_scores": after_first,
                     "starting_riichi_sticks": 1, "final_scores": after_last, "remaining_riichi_sticks": 1},
                ],
                "final_scores": [27000, 35000, 15000, 23000],
                "rankings": [
                    {"rank": 1, "seat": 1, "score": 35000},
                    {"rank": 2, "seat": 0, "score": 27000},
                    {"rank": 3, "seat": 3, "score": 23000},
                    {"rank": 4, "seat": 2, "score": 15000},
                ],
            }],
        }
        self.rows = [
            {"episode_id": eid, "group_id": group, "seat": 0,
             "terminal": True, "final_scores": scores, "remaining_riichi_sticks": 1}
            for eid, scores in ((self.first, after_first), (self.last, after_last))
        ]
        self.dataset = SimpleNamespace(
            manifest={
                "split_spec": {},
                "policy_metadata": {"seat_profiles": [
                    {"seat": seat, "ppo_sampling": seat == 0} for seat in range(4)
                ]},
            },
            shards=[SimpleNamespace(split="train", records=self.rows)],
        )

    def test_rank_reward_across_hands(self):
        matches = load_hanchan_matches(self.dataset, self.sidecar)
        source = [
            PpoTransition("shard", index, episode, 0, 0, 1, 0, -0.7, value, hand_reward, True, False, -1, 0.0)
            for index, (episode, value, hand_reward) in enumerate([
                (self.first, 0.25, 0.2), (self.last, -0.5, 0.0),
            ])
        ]
        trajectories, settlements, excluded = build_rank_trajectories(self.dataset, source, matches)
        first, last = trajectories[("hc-0001", 0)]
        self.assertEqual((first.reward, first.done, first.bootstrap_value), (0.0, False, -0.5))
        self.assertEqual((last.reward, last.done, last.bootstrap_value), (RANK_REWARDS[1], True, 0.0))
        self.assertEqual(settlements, {("hc-0001", 0): (2, 27000)})
        self.assertEqual(excluded, 0)

    def test_do_not_connect_across_missing_model_action(self):
        matches = load_hanchan_matches(self.dataset, self.sidecar)
        last = PpoTransition("shard", 1, self.last, 0, 0, 1, 0, -0.7, 0.0, 0.0, True, False, -1, 0.0)
        self.assertEqual(build_rank_trajectories(self.dataset, [last], matches), ({}, {}, 1))

    def test_seat_can_have_no_decisions_in_a_hand(self):
        self.rows[0]["seat"] = 1
        matches = load_hanchan_matches(self.dataset, self.sidecar)
        last = PpoTransition("shard", 1, self.last, 0, 0, 1, 0, -0.7, 0.0, 0.0, True, False, -1, 0.0)
        trajectories, _, excluded = build_rank_trajectories(self.dataset, [last], matches)
        self.assertEqual(trajectories[("hc-0001", 0)][0].reward, RANK_REWARDS[1])
        self.assertEqual(excluded, 0)

    def test_reject_forged_ranks_and_missing_hand(self):
        forged = copy.deepcopy(self.sidecar)
        ranks = forged["hanchan_matches"][0]["rankings"]
        ranks[0]["seat"], ranks[1]["seat"] = ranks[1]["seat"], ranks[0]["seat"]
        with self.assertRaisesRegex(DatasetValidationError, "invalid final rankings"):
            load_hanchan_matches(self.dataset, forged)
        forged = copy.deepcopy(self.sidecar)
        forged["hanchan_matches"][0]["hands"].pop(0)
        with self.assertRaisesRegex(DatasetValidationError, "missing or out of order"):
            load_hanchan_matches(self.dataset, forged)

    def test_reject_match_split_across_training_and_validation(self):
        self.dataset.shards = [
            SimpleNamespace(split="train", records=self.rows[:1]),
            SimpleNamespace(split="val", records=self.rows[1:]),
        ]
        with self.assertRaisesRegex(DatasetValidationError, "crosses dataset splits"):
            load_hanchan_matches(self.dataset, self.sidecar)


if __name__ == "__main__":
    unittest.main()
