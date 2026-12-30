"""
test_candidates.py - 評価値が近い手の候補一覧（get_candidate_moves）のテスト（Issue #268）。
"""

import importlib
import json
import random
import sys
import types
import unittest
from pathlib import Path
from unittest import mock

import alpha_beta
import alpha_beta_py
from board import BLACK, BOARD_SIZE, EMPTY, WHITE, get_valid_moves, make_move, opponent
from evaluator import WEIGHTS, evaluate, evaluate_final


def sample_positions(count=20, seed=1):
    """固定シードのランダム対局から、合法手が 2 つ以上ある局面 (board, player) を集める。"""
    rng = random.Random(seed)  # nosec B311
    positions = []
    while len(positions) < count:
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[3][3] = board[4][4] = WHITE
        board[3][4] = board[4][3] = BLACK
        player = BLACK
        while len(positions) < count:
            moves = get_valid_moves(board, player)
            if not moves:
                player = opponent(player)
                moves = get_valid_moves(board, player)
                if not moves:
                    break
            if len(moves) > 1 and rng.random() < 0.25:
                positions.append(([row[:] for row in board], player))
            move = rng.choice(moves)
            board = make_move(board, move[0], move[1], player)
            player = opponent(player)
    return positions


def minimax(board, depth, to_move, ai_player):
    """枝刈りも TT も使わない全探索。候補一覧の評価値を検算する基準。"""
    if depth == 0:
        return evaluate(board, ai_player)
    moves = get_valid_moves(board, to_move)
    if not moves:
        if not get_valid_moves(board, opponent(to_move)):
            return evaluate_final(board, ai_player, depth)
        return minimax(board, depth - 1, opponent(to_move), ai_player)
    scores = [minimax(make_move(board, r, c, to_move), depth - 1, opponent(to_move), ai_player)
              for r, c in moves]
    return max(scores) if to_move == ai_player else min(scores)


def expected_candidates(board, player, depth, margin):
    """全探索の評価値から、期待される候補一覧（位置重み順）を作る。"""
    moves = sorted(get_valid_moves(board, player), key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
    scores = [minimax(make_move(board, r, c, player), depth - 1, opponent(player), player)
              for r, c in moves]
    best = max(scores)
    return [m for m, s in zip(moves, scores) if s >= best - margin]


class CandidateMoveTests(unittest.TestCase):
    """get_candidate_moves が「最善 − margin 以上」の手だけを返すことを検証する。"""

    def test_matches_exhaustive_search(self):
        """パス条件: 全 (局面 × depth × margin) で全探索の結果と一致すること。"""
        ai = alpha_beta_py.AlphaBetaAI()
        for board, player in sample_positions():
            for depth in (1, 2, 3):
                for margin in (0, 10, 30):
                    self.assertEqual(
                        expected_candidates(board, player, depth, margin),
                        ai.get_candidate_moves(board, player, depth, margin),
                        msg=f"depth={depth} margin={margin} player={player} board={board}")

    def test_first_candidate_of_zero_margin_is_best_move(self):
        """パス条件: margin=0 の先頭候補が get_best_move の手と一致すること。"""
        ai = alpha_beta_py.AlphaBetaAI()
        for board, player in sample_positions():
            self.assertEqual(ai.get_best_move(board, player, 4),
                             ai.get_candidate_moves(board, player, 4, 0)[0])

    def test_matches_golden_data(self):
        """パス条件: C# と共有する golden データの候補一覧と一致すること。"""
        ai = alpha_beta_py.AlphaBetaAI()
        path = Path(__file__).parent / "test_data" / "candidates_golden.json"
        records = json.loads(path.read_text(encoding="utf-8"))
        self.assertGreater(len(records), 0)
        for r in records:
            actual = ai.get_candidate_moves(r["board"], r["player"], r["depth"], r["margin"])
            self.assertEqual(r["candidates"], [list(m) for m in actual])

    def test_no_valid_moves_returns_empty(self):
        """パス条件: 合法手がない局面では空リストを返すこと。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertEqual([], alpha_beta_py.AlphaBetaAI().get_candidate_moves(board, WHITE, 2, 10))


class StaleRustExtensionTests(unittest.TestCase):
    """get_candidate_moves を持たない古い Rust 拡張が残っている場合のシムの挙動。"""

    def test_falls_back_to_python_candidates(self):
        """パス条件: 例外にならず、純 Python 版と同じ候補一覧を返すこと。"""
        board, player = sample_positions(count=1)[0]
        expected = alpha_beta_py.AlphaBetaAI().get_candidate_moves(board, player, 2, 10)
        try:
            with mock.patch.dict(sys.modules, {"othello_ai_rust": types.ModuleType("othello_ai_rust")}):
                shim = importlib.reload(alpha_beta)
                actual = shim.AlphaBetaAI().get_candidate_moves(board, player, 2, 10)
        finally:
            importlib.reload(alpha_beta)  # 他のテストのために本来のバックエンドへ戻す

        self.assertEqual(expected, actual)


if __name__ == '__main__':
    unittest.main()
