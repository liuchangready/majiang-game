"""Validate complete half-match settlements and assemble seat-level PPO trajectories."""
from dataclasses import dataclass, replace
from typing import Any

from dataset_reader import DatasetValidationError, LoadedDataset, PpoTransition


HANCHAN_EXPORT_MODE = "ppo-hanchan-localhost"
HANCHAN_OBJECTIVE = "hanchan_final_rank_v1"
ROUND_OBJECTIVE = "round_score_v1"
RANK_REWARDS = (1.0, 1.0 / 3.0, -1.0 / 3.0, -1.0)
FINISH_REASONS = {"Bankruptcy", "NormalCompletion", "WestCompletion", "AgariYame"}


@dataclass(frozen=True)
class HanchanMatch:
    match_id: str
    split: str
    episodes: tuple[str, ...]
    ranks: tuple[int, ...]
    scores: tuple[int, ...]


def _require(condition: bool, detail: str) -> None:
    if not condition:
        raise DatasetValidationError("INVALID_HANCHAN_SETTLEMENT", detail)


def _read_scores(value: Any, context: str) -> list[int]:
    _require(isinstance(value, list) and len(value) == 4 and all(type(x) is int for x in value),
             f"{context} must contain four integer scores.")
    return value


def load_hanchan_matches(ds: LoadedDataset, sidecar: dict[str, Any]) -> list[HanchanMatch]:
    """Read matches from the already verified, hash-bound PPO sidecar."""
    matches = sidecar.get("hanchan_matches")
    episodes = sidecar.get("episodes")
    _require(isinstance(matches, list) and bool(matches) and isinstance(episodes, list),
             "Expected a nonempty hanchan_matches list and verified episodes.")
    sidecar_episodes = {entry["episode_id"]: entry for entry in episodes}
    listed_episodes: list[str] = []
    rows_by_episode = {}
    for shard in ds.shards:
        for row in shard.records:
            episode_id = row["episode_id"]
            prev_split, prev_row = rows_by_episode.setdefault(episode_id, (shard.split, row))
            _require(prev_split == shard.split and prev_row["group_id"] == row["group_id"],
                     f"{episode_id} crosses dataset groups or splits.")
    zero_entries = ds.manifest["split_spec"].get("zero_sample_episodes", [])
    zero_by_episode = {entry["episode_id"]: entry for entry in zero_entries}
    _require(len(zero_by_episode) == len(zero_entries), "Duplicate zero-sample half-match hand.")

    results = []
    groups = set()
    for index, match in enumerate(matches, start=1):
        match_id = f"hc-{index:04d}"
        _require(isinstance(match, dict) and match.get("match_id") == match_id,
                 f"Expected match {match_id} at ordinal {index}.")
        group = match.get("group_id")
        _require(isinstance(group, str) and bool(group) and group not in groups,
                 f"{match_id} has a missing or reused split group.")
        groups.add(group)
        reason = match.get("finish_reason")
        _require(isinstance(reason, str) and reason in FINISH_REASONS,
                 f"{match_id} has an invalid match finish reason.")
        hands = match.get("hands")
        _require(isinstance(hands, list) and bool(hands), f"{match_id} has no completed hands.")

        scores, sticks = [25000] * 4, 0
        splits = set()
        match_episodes = []
        for ordinal, hand in enumerate(hands, start=1):
            episode_id = f"{match_id}-r{ordinal}"
            ep = sidecar_episodes.get(episode_id, {})
            _require(isinstance(hand, dict) and hand.get("episode_id") == episode_id
                     and type(hand.get("ordinal")) is int and hand["ordinal"] == ordinal
                     and ep.get("room_id") == episode_id and ep.get("group_id") == group,
                     f"{episode_id} is missing or out of order.")
            start_scores = _read_scores(hand.get("starting_scores"), episode_id)
            start_sticks = hand.get("starting_riichi_sticks")
            _require(start_scores == scores and type(start_sticks) is int and start_sticks == sticks,
                     f"{episode_id} does not carry the preceding settlement into the next hand.")
            scores = _read_scores(hand.get("final_scores"), episode_id)
            sticks = hand.get("remaining_riichi_sticks")
            _require(type(sticks) is int and sticks >= 0 and sum(scores) + 1000 * sticks == 100000,
                     f"{episode_id} does not conserve scores and riichi sticks.")
            if episode_id in rows_by_episode:
                split, row = rows_by_episode[episode_id]
                splits.add(split)
                _require(row["group_id"] == group and row["terminal"] and row["final_scores"] == scores
                         and row.get("remaining_riichi_sticks") == sticks,
                         f"{episode_id} conflicts with the authority settlement in the dataset.")
            else:
                zero = zero_by_episode.get(episode_id, {})
                _require(zero.get("group_id") == group, f"{episode_id} is missing from the dataset manifest.")
                splits.add(zero["split"])
            match_episodes.append(episode_id)

        _require(len(splits) == 1, f"{match_id} crosses dataset splits.")
        expected_scores = list(scores)
        winner = min(range(4), key=lambda seat: (-scores[seat], seat))
        expected_scores[winner] += 1000 * sticks
        final_scores = _read_scores(match.get("final_scores"), match_id)
        _require(final_scores == expected_scores, f"{match_id} has an invalid final scores settlement.")
        seat_order = sorted(range(4), key=lambda seat: (-final_scores[seat], seat))
        expected_rankings = [
            {"rank": rank, "seat": seat, "score": final_scores[seat]}
            for rank, seat in enumerate(seat_order, start=1)
        ]
        rankings = match.get("rankings")
        _require(rankings == expected_rankings and all(
            type(value) is int for entry in rankings for value in entry.values()
        ), f"{match_id} has invalid final rankings.")
        ranks = tuple(seat_order.index(seat) + 1 for seat in range(4))
        results.append(HanchanMatch(match_id, next(iter(splits)), tuple(match_episodes), ranks, tuple(final_scores)))
        listed_episodes.extend(match_episodes)

    dataset_episodes = rows_by_episode.keys() | zero_by_episode.keys()
    _require(listed_episodes == list(sidecar_episodes) and dataset_episodes == sidecar_episodes.keys(),
             "Half matches must account for all PPO episodes in rollout order.")
    return results


def build_rank_trajectories(
    ds: LoadedDataset,
    transitions: list[PpoTransition],
    matches: list[HanchanMatch],
) -> tuple[dict[tuple[str, int], list[PpoTransition]], dict[tuple[str, int], tuple[int, int]], int]:
    """Give each clean seat trajectory the final placement reward at its last decision."""
    by_hand: dict[tuple[str, int], list[PpoTransition]] = {}
    for transition in transitions:
        by_hand.setdefault((transition.episode_id, transition.seat), []).append(transition)
    row_counts: dict[tuple[str, int], int] = {}
    for shard in ds.shards:
        for row in shard.records:
            key = (row["episode_id"], row["seat"])
            row_counts[key] = row_counts.get(key, 0) + 1

    trajectories = {}
    settlements = {}
    excluded = 0
    model_seats = sorted(entry["seat"] for entry in ds.manifest["policy_metadata"]["seat_profiles"]
                         if entry["ppo_sampling"])
    for match in matches:
        for seat in model_seats:
            segments = []
            for episode_id in match.episodes:
                hand_key = (episode_id, seat)
                count = row_counts.get(hand_key, 0)
                if not count:
                    continue
                hand = sorted(by_hand.get(hand_key, ()), key=lambda tr: tr.step_index)
                if len(hand) != count or not hand[-1].done or any(tr.truncated for tr in hand):
                    excluded += 1
                    break
                segments.extend(hand)
            else:
                if not segments:
                    continue
                key = (match.match_id, seat)
                rank = match.ranks[seat]
                settlements[key] = (rank, match.scores[seat])
                last = len(segments) - 1
                trajectories[key] = [
                    replace(tr, step_index=idx, done=idx == last,
                            reward=RANK_REWARDS[rank - 1] if idx == last else 0.0,
                            bootstrap_value=segments[idx + 1].value_estimate if idx < last else 0.0)
                    for idx, tr in enumerate(segments)
                ]
    return trajectories, settlements, excluded
