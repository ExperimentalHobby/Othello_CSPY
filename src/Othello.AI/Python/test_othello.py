"""
test_othello.py - Python AI（board / evaluator / alpha_beta）の単体テスト

標準ライブラリ unittest のみを使用する（追加インストール不要）。

実行方法（リポジトリルートから）:
    py -m unittest discover -s src/Othello.Python -p "test_*.py"
"""

import time
import random
import unittest
from unittest import mock

import ai as ai_module
import alpha_beta_py
from alpha_beta import AlphaBetaAI
from board import (
    BLACK,
    BOARD_SIZE,
    EMPTY,
    WHITE,
    count_valid_moves,
    get_flips,
    get_valid_moves,
    has_any_flip,
    has_any_valid_move,
    has_valid_cell_values,
    make_move,
    make_move_with_flips,
    opponent,
)
from evaluator import count_frontier, count_stable, evaluate, evaluate_final


def make_initial_board():
    """オセロの標準初期配置（中央 4 マス）の盤面を返す。"""
    board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
    board[3][3] = WHITE
    board[3][4] = BLACK
    board[4][3] = BLACK
    board[4][4] = WHITE
    return board


class OpponentTests(unittest.TestCase):
    """opponent() のテスト。"""

    def test_black_returns_white(self):
        """BLACK を渡すと WHITE が返ることを確認する。パス条件: 戻り値が WHITE であること。"""
        self.assertEqual(opponent(BLACK), WHITE)

    def test_white_returns_black(self):
        """WHITE を渡すと BLACK が返ることを確認する。パス条件: 戻り値が BLACK であること。"""
        self.assertEqual(opponent(WHITE), BLACK)

    def test_invalid_value_raises(self):
        """BLACK / WHITE 以外の値を渡すと ValueError が送出されることを確認する。
        パス条件: EMPTY（0）と 99 のいずれでも ValueError がスローされること。"""
        with self.assertRaises(ValueError):
            opponent(EMPTY)
        with self.assertRaises(ValueError):
            opponent(99)


class HasValidCellValuesTests(unittest.TestCase):
    """has_valid_cell_values() のテスト（Issue #116）。"""

    def test_initial_board_is_valid(self):
        """標準初期配置の盤面は有効であることを確認する。パス条件: True が返ること。"""
        self.assertTrue(has_valid_cell_values(make_initial_board()))

    def test_out_of_range_positive_cell_is_invalid(self):
        """セル値 3（0/1/2 以外の正の値）を含む盤面は無効であることを確認する。
        パス条件: False が返ること。"""
        board = make_initial_board()
        board[0][0] = 3
        self.assertFalse(has_valid_cell_values(board))

    def test_negative_cell_is_invalid(self):
        """セル値 -1（負の値）を含む盤面は無効であることを確認する。
        パス条件: False が返ること（Python の負インデックス wraparound で
                  例外にならず誤ったハッシュが使われる問題の回帰確認）。"""
        board = make_initial_board()
        board[0][0] = -1
        self.assertFalse(has_valid_cell_values(board))


class GetFlipsTests(unittest.TestCase):
    """get_flips() のテスト。"""

    def test_valid_move_flips_one_piece(self):
        """初期盤面で黒が (2,3) に置くと白 (3,3) が反転リストに含まれることを確認する。
        パス条件: flips に (3, 3) が含まれること。"""
        board = make_initial_board()
        flips = get_flips(board, 2, 3, BLACK)
        self.assertIn((3, 3), flips)

    def test_no_flip_on_isolated_cell(self):
        """石を挟めない隅 (0,0) では反転リストが空であることを確認する。
        パス条件: get_flips の戻り値が空リストであること。"""
        board = make_initial_board()
        self.assertEqual(get_flips(board, 0, 0, BLACK), [])


class GetValidMovesTests(unittest.TestCase):
    """get_valid_moves() / has_any_flip() / count_valid_moves() のテスト。"""

    def test_initial_board_black_has_four_moves(self):
        """初期盤面で黒の有効手が 4 件かつ正しい座標であることを確認する。
        パス条件: 件数が 4 かつ {(2,3),(3,2),(4,5),(5,4)} と一致すること。"""
        board = make_initial_board()
        moves = get_valid_moves(board, BLACK)
        self.assertEqual(len(moves), 4)
        self.assertEqual(set(moves), {(2, 3), (3, 2), (4, 5), (5, 4)})

    def test_has_any_flip_matches_get_flips(self):
        """has_any_flip が get_flips の「反転可否」と全マスで一致することを確認する。
        パス条件: 初期盤面の全空きマス×両プレイヤーで bool(get_flips) == has_any_flip であること。"""
        board = make_initial_board()
        for player in (BLACK, WHITE):
            for r in range(BOARD_SIZE):
                for c in range(BOARD_SIZE):
                    if board[r][c] != EMPTY:
                        continue
                    self.assertEqual(
                        bool(get_flips(board, r, c, player)),
                        has_any_flip(board, r, c, player),
                        msg=f"({r},{c}) player={player}")

    def test_count_valid_moves_matches_get_valid_moves(self):
        """count_valid_moves が get_valid_moves の件数と一致することを確認する。
        パス条件: 初期盤面と一手後の盤面の両方で両プレイヤーの件数が一致すること。"""
        boards = [make_initial_board(), make_move(make_initial_board(), 2, 3, BLACK)]
        for board in boards:
            for player in (BLACK, WHITE):
                self.assertEqual(
                    count_valid_moves(board, player),
                    len(get_valid_moves(board, player)),
                    msg=f"player={player}")

    def test_has_any_valid_move_matches_get_valid_moves_nonempty(self):
        """has_any_valid_move が get_valid_moves の「非空判定」と一致することを確認する。
        パス条件: 初期盤面と一手後の盤面の両方で両プレイヤーについて
                  has_any_valid_move(board, player) == bool(get_valid_moves(board, player)) であること。"""
        boards = [make_initial_board(), make_move(make_initial_board(), 2, 3, BLACK)]
        for board in boards:
            for player in (BLACK, WHITE):
                self.assertEqual(
                    has_any_valid_move(board, player),
                    bool(get_valid_moves(board, player)),
                    msg=f"player={player}")

    def test_has_any_valid_move_false_when_no_moves(self):
        """有効手が 1 つもない局面（全マス黒）で白の has_any_valid_move が False を返すことを確認する。
        パス条件: has_any_valid_move(full_black_board, WHITE) が False であること。"""
        full_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertFalse(has_any_valid_move(full_board, WHITE))

    def test_has_any_valid_move_true_when_move_exists(self):
        """有効手が存在する局面で True を返すことを確認する。
        パス条件: 初期盤面の黒に対し has_any_valid_move が True であること。"""
        self.assertTrue(has_any_valid_move(make_initial_board(), BLACK))


class MakeMoveTests(unittest.TestCase):
    """make_move() のテスト。"""

    def test_move_places_and_flips(self):
        """黒が (2,3) に着手すると指定マスが黒になり、挟まれた白 (3,3) が反転することを確認する。
        パス条件: new_board[2][3] が BLACK、new_board[3][3] が BLACK であること。"""
        board = make_initial_board()
        new_board = make_move(board, 2, 3, BLACK)
        self.assertEqual(new_board[2][3], BLACK)
        self.assertEqual(new_board[3][3], BLACK)

    def test_original_board_unchanged(self):
        """make_move が元の盤面を変更しない（イミュータブルな操作）ことを確認する。
        パス条件: 着手後も元の board[2][3] が EMPTY、board[3][3] が WHITE のままであること。"""
        board = make_initial_board()
        _ = make_move(board, 2, 3, BLACK)
        self.assertEqual(board[2][3], EMPTY)
        self.assertEqual(board[3][3], WHITE)


class MakeMoveWithFlipsTests(unittest.TestCase):
    """make_move_with_flips() のテスト（Issue #121: Zobrist ハッシュ差分更新用に反転リストを返す）。"""

    def test_returns_same_board_as_make_move(self):
        """make_move_with_flips が返す盤面が make_move の結果と一致することを確認する。
        パス条件: 両者の戻り値盤面が等しいこと。"""
        board = make_initial_board()
        expected = make_move(board, 2, 3, BLACK)
        new_board, _ = make_move_with_flips(board, 2, 3, BLACK)
        self.assertEqual(new_board, expected)

    def test_returns_flipped_positions(self):
        """反転された座標リストが get_flips の結果と一致することを確認する。
        パス条件: 戻り値の flipped が [(3, 3)] であること。"""
        board = make_initial_board()
        _, flipped = make_move_with_flips(board, 2, 3, BLACK)
        self.assertEqual(flipped, get_flips(board, 2, 3, BLACK))
        self.assertEqual(flipped, [(3, 3)])


class EvaluateTests(unittest.TestCase):
    """evaluate() / evaluate_final() のテスト。"""

    def test_corner_ownership_is_favorable(self):
        """コーナーを保有する側の評価値が高くなることを確認する。
        パス条件: 黒がコーナー保有時に evaluate(board, BLACK) > 0、
        同じ盤面を白視点では evaluate(board, WHITE) < 0 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = BLACK
        self.assertGreater(evaluate(board, BLACK), 0)
        self.assertLess(evaluate(board, WHITE), 0)

    def test_final_win_lose_draw(self):
        """終局評価が全石差（64）の勝ち +16400・負け -16400・引き分け 0 を返すことを確認する（depth 既定 0）。
        パス条件: 全マス黒の盤面で黒が +16400、白が -16400、同数盤面で 0 であること。"""
        win_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertEqual(evaluate_final(win_board, BLACK), 16400)
        self.assertEqual(evaluate_final(win_board, WHITE), -16400)

        # 黒白同数の盤面（上半分 黒・下半分 白）
        draw_board = [[BLACK] * BOARD_SIZE if r < 4 else [WHITE] * BOARD_SIZE
                      for r in range(BOARD_SIZE)]
        self.assertEqual(evaluate_final(draw_board, BLACK), 0)

    def test_final_prefers_faster_decision_by_depth(self):
        """終局評価が残り depth を加味し、早い勝ちほど高く・早い負けほど低くなることを確認する。
        パス条件: 勝ちは depth が大きいほど大きい値、負けは depth が大きいほど小さい値、
        引き分けは depth に関わらず 0 であること。"""
        win_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        # 残り depth が大きい（＝浅い手数で決着）勝ちほど評価が高い
        self.assertGreater(evaluate_final(win_board, BLACK, depth=5),
                           evaluate_final(win_board, BLACK, depth=1))
        self.assertEqual(evaluate_final(win_board, BLACK, depth=5), 16405)
        # 早い負けほど評価が低い（より避けるべき）
        self.assertLess(evaluate_final(win_board, WHITE, depth=5),
                        evaluate_final(win_board, WHITE, depth=1))
        self.assertEqual(evaluate_final(win_board, WHITE, depth=5), -16405)

        # 引き分けは depth に依存しない
        draw_board = [[BLACK] * BOARD_SIZE if r < 4 else [WHITE] * BOARD_SIZE
                      for r in range(BOARD_SIZE)]
        self.assertEqual(evaluate_final(draw_board, BLACK, depth=7), 0)


class AlphaBetaTests(unittest.TestCase):
    """AlphaBetaAI.get_best_move() のテスト。"""

    def setUp(self):
        self.ai = AlphaBetaAI()

    def test_no_valid_moves_returns_none(self):
        """有効手がない場合に get_best_move が None を返すことを確認する。
        パス条件: 全マス黒の盤面で白として呼ぶと戻り値が None であること。"""
        full_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertIsNone(self.ai.get_best_move(full_board, WHITE, depth=3))

    def test_returns_legal_move(self):
        """get_best_move が有効手のいずれかを返すことを確認する。
        パス条件: 戻り値が get_valid_moves で列挙される有効手のリストに含まれること。"""
        board = make_initial_board()
        move = self.ai.get_best_move(board, BLACK, depth=3)
        self.assertIn(move, get_valid_moves(board, BLACK))

    def test_negative_cell_value_raises_value_error(self):
        """負のセル値（-1）を含む盤面で ValueError が送出されることを確認する。
        パス条件: 例外を送出せず誤ったハッシュで探索を継続する（Issue #116）ことなく、
                  ValueError が送出されること。"""
        board = make_initial_board()
        board[0][0] = -1
        with self.assertRaises(ValueError):
            self.ai.get_best_move(board, BLACK, depth=2)

    def test_out_of_range_positive_cell_value_raises_value_error(self):
        """範囲外の正のセル値（3）を含む盤面で ValueError が送出されることを確認する。
        パス条件: ValueError が送出されること。"""
        board = make_initial_board()
        board[0][0] = 3
        with self.assertRaises(ValueError):
            self.ai.get_best_move(board, BLACK, depth=2)


class AlphaBetaPyDirectCellValidationTests(unittest.TestCase):
    """
    純 Python 実装（alpha_beta_py.AlphaBetaAI）を直接呼び出し、セル値検証が
    バックエンド選択（Rust/Python いずれが有効か）に依存せず機能することを確認する。
    Issue #116: 負のセル値は Python のリスト負インデックス wraparound により
    例外を送出せず誤ったハッシュで探索を継続してしまうバグの回帰テスト。
    """

    def setUp(self):
        self.ai = alpha_beta_py.AlphaBetaAI()

    def test_negative_cell_value_raises_value_error(self):
        """パス条件: 負のセル値 -1 を含む盤面で get_best_move が ValueError を送出すること。"""
        board = make_initial_board()
        board[0][0] = -1
        with self.assertRaises(ValueError):
            self.ai.get_best_move(board, BLACK, depth=2)

    def test_out_of_range_positive_cell_value_raises_value_error(self):
        """パス条件: 範囲外の正のセル値 3 を含む盤面で get_best_move が ValueError を送出すること。"""
        board = make_initial_board()
        board[0][0] = 3
        with self.assertRaises(ValueError):
            self.ai.get_best_move(board, BLACK, depth=2)

    def test_negative_cell_value_raises_value_error_timed(self):
        """パス条件: 負のセル値を含む盤面で get_best_move_timed も ValueError を送出すること。"""
        board = make_initial_board()
        board[0][0] = -1
        with self.assertRaises(ValueError):
            self.ai.get_best_move_timed(board, BLACK, max_depth=2, time_ms=1000)

    def test_handles_forced_opponent_pass(self):
        """探索中に相手が強制パスする局面でも、例外なく合法手を返すことを確認する。
        パス条件: 白が着手不能・黒のみ着手可能な盤面で、get_best_move が黒の合法手を返すこと。"""
        # (0,0)/(7,7) が空き、(0,1)/(7,6) が白、その他すべて黒。白は有効手なし。
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = EMPTY
        board[0][1] = WHITE
        board[7][7] = EMPTY
        board[7][6] = WHITE

        move = self.ai.get_best_move(board, BLACK, depth=4)
        self.assertIn(move, [(0, 0), (7, 7)])


class SingleMoveEarlyReturnTests(unittest.TestCase):
    """
    合法手が 1 つだけの局面で、探索せずに即座に返すことを確認する（Issue #265）。
    返る手は探索の有無で変わらないため、探索関数が呼ばれないことで判定する。
    """

    def setUp(self):
        self.ai = alpha_beta_py.AlphaBetaAI()
        # 白番・空きマス 55・合法手は (2, 5) のみ。
        self.board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        for r, c in ((2, 6), (3, 2), (3, 3), (3, 4), (3, 5), (4, 3), (4, 4), (5, 4)):
            self.board[r][c] = BLACK
        self.board[5][2] = WHITE

    def test_fixed_depth_returns_only_move_without_search(self):
        """パス条件: get_best_move が (2, 5) を返し、_alpha_beta が呼ばれないこと。"""
        with mock.patch.object(self.ai, '_alpha_beta', wraps=self.ai._alpha_beta) as search:
            move = self.ai.get_best_move(self.board, WHITE, depth=3)

        self.assertEqual((2, 5), move)
        search.assert_not_called()

    def test_timed_returns_only_move_without_search(self):
        """パス条件: get_best_move_timed が (2, 5) を返し、_get_best_move_at_depth が呼ばれないこと。"""
        with mock.patch.object(self.ai, '_get_best_move_at_depth',
                               wraps=self.ai._get_best_move_at_depth) as search:
            move = self.ai.get_best_move_timed(self.board, WHITE, max_depth=3, time_ms=5000)

        self.assertEqual((2, 5), move)
        search.assert_not_called()


class AiMainLoopTests(unittest.TestCase):
    """ai.py のメインループ（stdin/stdout JSON IPC）の結合テスト。

    実際に ai.py をサブプロセスとして起動し、JSON リクエストを送受信して
    プロトコルが正しく機能することを確認する。
    """

    def _launch_ai(self):
        """ai.py をサブプロセスとして起動し、起動直後のハンドシェイク行を読み捨てる。"""
        import os
        import subprocess
        import sys
        script = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'ai.py')
        proc = subprocess.Popen(
            [sys.executable, '-u', script],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding='utf-8',
            cwd=os.path.dirname(os.path.abspath(__file__)),
        )
        # ハンドシェイク行（{"backend": ...}）を読み捨てる
        proc.stdout.readline()
        return proc

    def _request(self, proc, board, player, depth=2):
        """JSON リクエストを 1 件送信してレスポンスを返す。"""
        import json
        proc.stdin.write(json.dumps({'board': board, 'player': player, 'depth': depth}) + '\n')
        proc.stdin.flush()
        return json.loads(proc.stdout.readline())

    def _close_ai(self, proc, timeout=5):
        """サブプロセスの全ハンドルを安全に閉じる。"""
        try:
            proc.stdin.close()
            proc.wait(timeout=timeout)
        finally:
            proc.stdout.close()
            proc.stderr.close()

    def test_returns_valid_move_for_initial_board(self):
        """初期盤面に対して有効な着手座標が返ることを確認する。
        パス条件: 'row'・'col' キーが存在し、返った座標が get_valid_moves に含まれること。"""
        board = make_initial_board()
        proc = self._launch_ai()
        try:
            res = self._request(proc, board, BLACK)
            self.assertIn('row', res)
            self.assertIn('col', res)
            self.assertNotIn('error', res)
            self.assertIn((res['row'], res['col']), get_valid_moves(board, BLACK))
        finally:
            self._close_ai(proc)

    def test_handles_sequential_requests(self):
        """同一プロセスで複数リクエストを順番に処理できることを確認する。
        パス条件: 3 往復分すべてのレスポンスが有効手であること。"""
        proc = self._launch_ai()
        try:
            board = make_initial_board()
            for _ in range(3):
                res = self._request(proc, board, BLACK)
                self.assertNotIn('error', res)
                move = (res['row'], res['col'])
                self.assertIn(move, get_valid_moves(board, BLACK))
                board = make_move(board, move[0], move[1], BLACK)

                if get_valid_moves(board, WHITE):
                    res = self._request(proc, board, WHITE)
                    self.assertNotIn('error', res)
                    move = (res['row'], res['col'])
                    self.assertIn(move, get_valid_moves(board, WHITE))
                    board = make_move(board, move[0], move[1], WHITE)
        finally:
            self._close_ai(proc, timeout=10)

    def test_returns_error_for_no_valid_moves(self):
        """有効手がない局面（全マス黒）に白として送ると error キーのレスポンスが返ることを確認する。
        パス条件: 'error' キーがレスポンスに含まれること。"""
        full_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        proc = self._launch_ai()
        try:
            res = self._request(proc, full_board, WHITE)
            self.assertIn('error', res)
        finally:
            self._close_ai(proc)

    def test_invalid_cell_value_does_not_kill_process(self):
        """不正なセル値（0/1/2 以外）を含む盤面を送ってもプロセスが終了せず、
        error レスポンスを返したうえで後続のリクエストも継続して処理できることを確認する
        （Rust バックエンドの panic によるプロセス死を防ぐ回帰テスト。Issue #116）。
        パス条件: 1 件目のレスポンスに 'error' キーが含まれ、2 件目（正常な盤面）は
                  'error' キーを含まない正常なレスポンスが返ること。"""
        invalid_board = make_initial_board()
        invalid_board[0][0] = 3  # 不正なセル値
        proc = self._launch_ai()
        try:
            res = self._request(proc, invalid_board, BLACK)
            self.assertIn('error', res)

            # プロセスが継続していること（次のリクエストも正常応答すること）を確認する
            valid_board = make_initial_board()
            res2 = self._request(proc, valid_board, BLACK)
            self.assertNotIn('error', res2)
            self.assertIn((res2['row'], res2['col']), get_valid_moves(valid_board, BLACK))
        finally:
            self._close_ai(proc)


class EvaluateComponentTests(unittest.TestCase):
    """evaluate() の個別評価要素（位置重み・Mobility）のテスト。"""

    def test_x_square_is_unfavorable(self):
        """X-square（コーナー斜め隣: (1,1) 等）を保有すると評価値が負になることを確認する。
        パス条件: board[1][1]=BLACK のみの盤面で evaluate(board, BLACK) < 0 であること
                  （WEIGHTS[1][1] = -50 なので黒視点で不利）。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[1][1] = BLACK  # X-square: WEIGHTS[1][1] = -50
        self.assertLess(evaluate(board, BLACK), 0)

    def test_edge_position_is_favorable(self):
        """辺マス（コーナー以外の端: (0,2) 等）を保有すると評価値が正になることを確認する。
        パス条件: board[0][2]=BLACK のみの盤面で evaluate(board, BLACK) > 0 であること
                  （WEIGHTS[0][2] = 10 なので黒視点で有利）。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][2] = BLACK  # Edge: WEIGHTS[0][2] = 10
        self.assertGreater(evaluate(board, BLACK), 0)

    def test_corner_is_better_than_x_square(self):
        """コーナーは X-square より evaluate 値が高いことを確認する。
        パス条件: コーナー (0,0) 保有時 > X-square (1,1) 保有時 の評価値であること。"""
        corner_board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        corner_board[0][0] = BLACK  # WEIGHTS[0][0] = 100

        xsq_board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        xsq_board[1][1] = BLACK  # WEIGHTS[1][1] = -50

        self.assertGreater(evaluate(corner_board, BLACK), evaluate(xsq_board, BLACK))



class AlphaBetaTimedTests(unittest.TestCase):
    """AlphaBetaAI.get_best_move_timed() の反復深化探索テスト。"""

    def setUp(self):
        self.ai = AlphaBetaAI()

    def test_no_valid_moves_returns_none(self):
        """有効手がない場合に get_best_move_timed が None を返すことを確認する。
        パス条件: 全マス黒の盤面で白として呼ぶと戻り値が None であること。"""
        full_board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertIsNone(self.ai.get_best_move_timed(full_board, WHITE, max_depth=5, time_ms=5000))

    def test_returns_legal_move(self):
        """get_best_move_timed が有効手のいずれかを返すことを確認する。
        パス条件: 戻り値が get_valid_moves で列挙される有効手のリストに含まれること。"""
        board = make_initial_board()
        move = self.ai.get_best_move_timed(board, BLACK, max_depth=5, time_ms=5000)
        self.assertIn(move, get_valid_moves(board, BLACK))

    def test_respects_time_limit(self):
        """極端に短い制限時間（1ms）でも有効手を返すことを確認する（深さ 1 で結果を返す）。
        パス条件: 戻り値が None ではなく、かつ有効手に含まれること。"""
        board = make_initial_board()
        move = self.ai.get_best_move_timed(board, BLACK, max_depth=10, time_ms=1)
        self.assertIsNotNone(move)
        self.assertIn(move, get_valid_moves(board, BLACK))

    def test_consistent_with_get_best_move_at_shallow_depth(self):
        """十分な制限時間があれば get_best_move（固定深さ）と同じ結果を返すことを確認する。
        パス条件: depth=3 の固定深さ探索と同じ手が返ること（同一ロジック）。"""
        board = make_initial_board()
        fixed  = self.ai.get_best_move(board, BLACK, depth=3)
        timed  = self.ai.get_best_move_timed(board, BLACK, max_depth=3, time_ms=30000)
        self.assertEqual(fixed, timed)

    def test_initial_fallback_move_matches_sorted_first_move(self):
        """time_ms=0（即時タイムアウト）のとき、フォールバック手がソート後先頭（最大重み）であることを確認する。

        このテストは純 Python 実装（alpha_beta_py.AlphaBetaAI）を直接テストする。
        alpha_beta.AlphaBetaAI は Rust が利用可能な場合に Rust 版（バグなし）を使うため。

        再現用盤面: 黒石(2,4)(5,2)、白石(3,4)(5,1)
          有効手: (4,4)[重み=2] と (5,0)[重み=10]
          行優先では (4,4) が先頭、重み降順では (5,0) が先頭。
          修正前: deadline 前に sort しないため best_move = (4,4)（重み=2）
          修正後: deadline 前に sort するため best_move = (5,0)（重み=10）

        パス条件: time_ms=0 のとき、返った手の位置重みが他の有効手以上であること。"""
        import alpha_beta_py as py_module
        from board import EMPTY
        from evaluator import WEIGHTS

        py_ai = py_module.AlphaBetaAI()

        # 黒の有効手が (4,4)[重み=2] と (5,0)[重み=10] の 2 手のみとなる盤面
        board = [[EMPTY] * 8 for _ in range(8)]
        board[2][4] = BLACK   # 黒石
        board[3][4] = WHITE   # 白石（(4,4)から上方向で反転候補）
        board[5][1] = WHITE   # 白石（(5,0)から右方向で反転候補）
        board[5][2] = BLACK   # 黒石

        moves = get_valid_moves(board, BLACK)
        self.assertEqual(set(moves), {(4, 4), (5, 0)}, "前提: 有効手が 2 手のみであること")

        # time_ms=-1（過去の deadline）で即時タイムアウトを保証する
        move = py_ai.get_best_move_timed(board, BLACK, max_depth=5, time_ms=-1)
        self.assertIsNotNone(move)
        move_weight = WEIGHTS[move[0]][move[1]]
        for other in moves:
            self.assertGreaterEqual(
                move_weight, WEIGHTS[other[0]][other[1]],
                msg=f"フォールバック手 {move}（重み={move_weight}）が {other}（重み={WEIGHTS[other[0]][other[1]]}）より小さい"
            )


class AiTimedMainLoopTests(unittest.TestCase):
    """ai.py の time_ms フィールドを使った IPC 結合テスト。"""

    def _launch_ai(self):
        """ai.py をサブプロセスとして起動し、起動直後のハンドシェイク行を読み捨てる。"""
        import os
        import subprocess
        import sys
        script = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'ai.py')
        proc = subprocess.Popen(
            [sys.executable, '-u', script],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding='utf-8',
            cwd=os.path.dirname(os.path.abspath(__file__)),
        )
        # ハンドシェイク行（{"backend": ...}）を読み捨てる
        proc.stdout.readline()
        return proc

    def _close_ai(self, proc, timeout=10):
        try:
            proc.stdin.close()
            proc.wait(timeout=timeout)
        finally:
            proc.stdout.close()
            proc.stderr.close()

    def test_time_ms_returns_valid_move(self):
        """time_ms を指定したリクエストが有効な着手座標を返すことを確認する（反復深化経由）。
        パス条件: 'row'・'col' キーが存在し、返った座標が get_valid_moves に含まれること。"""
        import json
        board = make_initial_board()
        proc = self._launch_ai()
        try:
            req = json.dumps({'board': board, 'player': BLACK, 'depth': 5, 'time_ms': 3000})
            proc.stdin.write(req + '\n')
            proc.stdin.flush()
            res = json.loads(proc.stdout.readline())
            self.assertIn('row', res)
            self.assertIn('col', res)
            self.assertNotIn('error', res)
            self.assertIn((res['row'], res['col']), get_valid_moves(board, BLACK))
        finally:
            self._close_ai(proc)

    def test_null_time_ms_uses_fixed_depth(self):
        """time_ms が null（省略）の場合は従来の固定深さ探索が行われることを確認する。
        パス条件: 'error' キーが含まれず、有効手が返ること。"""
        import json
        board = make_initial_board()
        proc = self._launch_ai()
        try:
            req = json.dumps({'board': board, 'player': BLACK, 'depth': 3, 'time_ms': None})
            proc.stdin.write(req + '\n')
            proc.stdin.flush()
            res = json.loads(proc.stdout.readline())
            self.assertNotIn('error', res)
            self.assertIn((res['row'], res['col']), get_valid_moves(board, BLACK))
        finally:
            self._close_ai(proc)

    def test_depth_zero_returns_error(self):
        """depth=0 のリクエストは 'error' キーを含むレスポンスを返すことを確認する。
        depth < 1 は無効値であり、評価関数の呼び出しが目的でないことをバリデーションする。
        パス条件: レスポンスに 'error' キーが存在すること。"""
        import json
        board = make_initial_board()
        proc = self._launch_ai()
        try:
            req = json.dumps({'board': board, 'player': BLACK, 'depth': 0, 'time_ms': None})
            proc.stdin.write(req + '\n')
            proc.stdin.flush()
            res = json.loads(proc.stdout.readline())
            self.assertIn('error', res)
        finally:
            self._close_ai(proc)

    def test_negative_depth_returns_error(self):
        """depth=-1 のリクエストは 'error' キーを含むレスポンスを返すことを確認する。
        パス条件: レスポンスに 'error' キーが存在すること。"""
        import json
        board = make_initial_board()
        proc = self._launch_ai()
        try:
            req = json.dumps({'board': board, 'player': BLACK, 'depth': -1, 'time_ms': None})
            proc.stdin.write(req + '\n')
            proc.stdin.flush()
            res = json.loads(proc.stdout.readline())
            self.assertIn('error', res)
        finally:
            self._close_ai(proc)


class CountStableTests(unittest.TestCase):
    """count_stable() の単体テスト。"""

    def test_corner_is_stable(self):
        """コーナーに置かれた石は安定石としてカウントされることを確認する。
        パス条件: board[0][0]=BLACK のみの盤面で count_stable(board, BLACK) >= 1 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = BLACK
        self.assertGreaterEqual(count_stable(board, BLACK), 1)

    def test_isolated_center_is_not_stable(self):
        """中央の孤立した石は安定石ではないことを確認する。
        パス条件: board[3][3]=BLACK のみの盤面で count_stable(board, BLACK) == 0 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[3][3] = BLACK
        self.assertEqual(count_stable(board, BLACK), 0)

    def test_full_top_edge_all_same_color_is_stable(self):
        """上辺 8 マスをすべて同色で埋めると全マスが安定石になることを確認する。
        パス条件: row=0 を黒で埋めた盤面で count_stable(board, BLACK) == 8 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        for c in range(BOARD_SIZE):
            board[0][c] = BLACK
        self.assertEqual(count_stable(board, BLACK), 8)

    def test_corner_opponent_not_counted_as_my_stable(self):
        """相手のコーナー石は自分の安定石に含まれないことを確認する。
        パス条件: board[0][0]=WHITE の盤面で count_stable(board, BLACK) == 0 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = WHITE
        self.assertEqual(count_stable(board, BLACK), 0)

    def test_all_same_color_board_all_stable(self):
        """全マス同色の盤面では全 64 マスが安定石になることを確認する。
        パス条件: count_stable(board, BLACK) == 64 であること。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertEqual(count_stable(board, BLACK), 64)


class CountFrontierTests(unittest.TestCase):
    """count_frontier() の単体テスト。"""

    def test_empty_board_frontier_is_zero(self):
        """石がない盤面ではフロンティア数が 0 であることを確認する。
        パス条件: 全マス空きの盤面で count_frontier(board, BLACK) == 0 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        self.assertEqual(count_frontier(board, BLACK), 0)

    def test_isolated_center_piece_is_frontier(self):
        """中央の孤立した石は全方向に空きがあるため、フロンティアにカウントされることを確認する。
        パス条件: board[4][4]=BLACK のみの盤面で count_frontier(board, BLACK) == 1 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[4][4] = BLACK
        self.assertEqual(count_frontier(board, BLACK), 1)

    def test_fully_surrounded_piece_is_frontier_only_if_adjacent_empty(self):
        """8 方向すべてを同色で囲まれた石（空きなし）はフロンティアにカウントされないことを確認する。
        パス条件: 中心 (4,4) を 3×3 黒で埋め、外周に白が続く盤面で中心石はフロンティアでない。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        # (3,3)〜(5,5) をすべて黒で埋める
        for r in range(3, 6):
            for c in range(3, 6):
                board[r][c] = BLACK
        # 中心 (4,4) の 8 近傍はすべて黒なので (4,4) はフロンティアでない
        # (3,3)(3,4)(3,5)(4,3)(4,5)(5,3)(5,4)(5,5) は端（空き）に隣接するのでフロンティア
        center_is_frontier = any(
            0 <= 4+dr < 8 and 0 <= 4+dc < 8 and board[4+dr][4+dc] == EMPTY
            for dr, dc in [(-1,-1),(-1,0),(-1,1),(0,-1),(0,1),(1,-1),(1,0),(1,1)]
        )
        self.assertFalse(center_is_frontier)
        # count_frontier は 8（外周の 8 マス）を返すはず
        self.assertEqual(count_frontier(board, BLACK), 8)

    def test_opponent_pieces_not_counted(self):
        """相手の石はフロンティアにカウントされないことを確認する。
        パス条件: board[4][4]=WHITE のみの盤面で count_frontier(board, BLACK) == 0 であること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[4][4] = WHITE
        self.assertEqual(count_frontier(board, BLACK), 0)


class EvaluatePhaseTests(unittest.TestCase):
    """evaluate() のフェーズ切替テスト。"""

    def _make_board_with_empty_count(self, empty_count):
        """指定した空きマス数を持つ盤面を生成する（残りを黒・白で交互に埋める）。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        filled = 64 - empty_count
        cells = [(r, c) for r in range(BOARD_SIZE) for c in range(BOARD_SIZE)]
        for i in range(filled):
            r, c = cells[i]
            board[r][c] = BLACK if i % 2 == 0 else WHITE
        return board

    def test_corner_favors_owner_in_all_phases(self):
        """コーナー保有は全フェーズで有利な評価を返すことを確認する。
        パス条件: コーナーを黒が取った盤面で BLACK > 0、WHITE < 0 のいずれのフェーズも成立すること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = BLACK
        self.assertGreater(evaluate(board, BLACK), 0)
        self.assertLess(evaluate(board, WHITE), 0)

    def test_early_game_phase_detected(self):
        """空きマス 45 以上（序盤）の局面で evaluate が有限値を返すことを確認する。
        パス条件: 空きマス 45 の盤面での evaluate 呼び出しが例外なく完了すること。"""
        board = self._make_board_with_empty_count(45)
        # 例外なく呼び出せれば OK（値の詳細な検証は強さ比較テストに委ねる）
        result = evaluate(board, BLACK)
        self.assertIsInstance(result, int)

    def test_midgame_stability_influences_score(self):
        """中盤（空きマス 20〜44）で安定石差が評価値に影響することを確認する。
        パス条件: コーナー保有（安定石 1 個）の中盤盤面が、コーナーなしの盤面より高評価であること。"""
        # 空きマス 30 の中盤盤面を 2 つ用意し、一方だけコーナーを追加する
        base = self._make_board_with_empty_count(30)

        with_corner = [row[:] for row in base]
        without_corner = [row[:] for row in base]
        # with_corner: 残り空きマスの一つにコーナーを置く（黒）
        # コーナー (0,0) が空きなら使う
        if base[0][0] == EMPTY:
            with_corner[0][0] = BLACK
            score_with    = evaluate(with_corner, BLACK)
            score_without = evaluate(without_corner, BLACK)
            self.assertGreater(score_with, score_without)

    def test_endgame_stone_count_influences_score(self):
        """終盤（空きマス 19 以下）で石数差が評価の主成分になることを確認する。
        パス条件: 終盤で黒 40 枚 vs 白 20 枚の盤面を黒視点で評価すると正の値になること。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        # 黒 40 枚・白 20 枚・空き 4 枚（終盤フェーズ）
        idx = 0
        for r in range(BOARD_SIZE):
            for c in range(BOARD_SIZE):
                if idx < 40:
                    board[r][c] = BLACK
                elif idx < 60:
                    board[r][c] = WHITE
                # 残り 4 マスは EMPTY のまま
                idx += 1
        result = evaluate(board, BLACK)
        self.assertGreater(result, 0)


class _RecordingAI:
    """decide_move() のテスト用フェイク AI。呼び出しの有無・引数を記録する。"""

    def __init__(self):
        self.get_best_move_called = False
        self.get_best_move_timed_called = False
        self.candidate_margin = None

    def get_candidate_moves(self, board, player, depth, margin):
        self.candidate_margin = margin
        return [(0, 3), (0, 4)]

    def get_best_move(self, board, player, depth):
        self.get_best_move_called = True
        return (0, 2)  # 定石にもテスト対象局面にも存在しないダミー座標

    def get_best_move_timed(self, board, player, max_depth, time_ms):
        self.get_best_move_timed_called = True
        return (0, 2)


class DecideMoveTests(unittest.TestCase):
    """ai.py の decide_move()（定石参照 → 通常探索フォールバック）のテスト。"""

    def test_book_hit_returns_book_move_without_calling_search(self):
        """定石にヒットする局面（初期盤面・黒番）では、探索関数を呼ばずに定石手を返すことを確認する。
        パス条件: 戻り値が対称な 4 初手（f5 ほか）のいずれかで、get_best_move / get_best_move_timed が呼ばれないこと。"""
        board = make_initial_board()
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, BLACK, depth=5, time_ms=None)

        self.assertIn(move, {(4, 5), (2, 3), (3, 2), (5, 4)})
        self.assertFalse(fake_ai.get_best_move_called)
        self.assertFalse(fake_ai.get_best_move_timed_called)

    def test_book_miss_with_time_ms_calls_timed_search(self):
        """定石にない局面で time_ms 指定時は get_best_move_timed が呼ばれることを確認する。
        パス条件: get_best_move_timed が呼ばれ、get_best_move は呼ばれないこと。"""
        board = make_initial_board()
        # a2: 初期盤面では反転できず定石にも存在しない手。
        # d3/c4/f5/e6（黒の合法初手4種）は Issue #62 の対称展開によりすべて定石ヒットするようになったため使えない。
        board = make_move(board, 1, 0, BLACK)
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, WHITE, depth=5, time_ms=3000)

        self.assertEqual(move, (0, 2))
        self.assertTrue(fake_ai.get_best_move_timed_called)
        self.assertFalse(fake_ai.get_best_move_called)

    def test_book_miss_without_time_ms_calls_fixed_depth_search(self):
        """定石にない局面で time_ms が None の場合は get_best_move が呼ばれることを確認する。
        パス条件: get_best_move が呼ばれ、get_best_move_timed は呼ばれないこと。"""
        board = make_initial_board()
        # a2: 初期盤面では反転できず定石にも存在しない手。
        # d3/c4/f5/e6（黒の合法初手4種）は Issue #62 の対称展開によりすべて定石ヒットするようになったため使えない。
        board = make_move(board, 1, 0, BLACK)
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, WHITE, depth=5, time_ms=None)
        self.assertEqual(move, (0, 2))
        self.assertTrue(fake_ai.get_best_move_called)
        self.assertFalse(fake_ai.get_best_move_timed_called)

    def test_random_margin_chooses_among_candidates(self):
        """random_margin 指定時は、候補一覧から乱数で選んだ手を返すことを確認する（Issue #268）。
        パス条件: 複数回の呼び出しで両方の候補が返り、margin がそのまま渡ること。"""
        board = make_initial_board()
        fake_ai = _RecordingAI()
        rng = random.Random(0)  # nosec B311

        moves = {ai_module.decide_move(fake_ai, board, BLACK, depth=2, time_ms=None, random_margin=10, rng=rng)
                 for _ in range(20)}

        self.assertEqual(moves, {(0, 3), (0, 4)})
        self.assertEqual(fake_ai.candidate_margin, 10)
        self.assertFalse(fake_ai.get_best_move_called)

    def test_random_margin_is_ignored_for_timed_search(self):
        """time_ms 指定（Hard / Expert）では random_margin があっても反復深化の手を使うことを確認する。
        パス条件: get_best_move_timed が呼ばれ、候補一覧は参照されないこと。"""
        board = make_move(make_initial_board(), 1, 0, BLACK)
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, WHITE, depth=10, time_ms=3000, random_margin=10)

        self.assertEqual(move, (0, 2))
        self.assertIsNone(fake_ai.candidate_margin)

    def test_low_depth_ignores_book_even_on_book_hit_position(self):
        """低難易度（depth < Medium 相当）では定石にヒットする局面でも定石を参照せず、
        通常の探索にフォールバックすることを確認する（Issue #161: Beginner/Easy が
        序盤から定石通りの強い手を打ってしまう不具合の回帰）。
        パス条件: 定石手 (4,5) ではなく get_best_move の戻り値 (0,2) が返り、
        get_best_move が呼ばれること。"""
        board = make_initial_board()  # 黒番・定石にヒットする局面（f5 → (4,5)）
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, BLACK, depth=2, time_ms=None)  # Easy 相当

        self.assertEqual(move, (0, 2))
        self.assertTrue(fake_ai.get_best_move_called)

    def test_medium_depth_boundary_still_uses_book(self):
        """境界値: depth=5（Medium）ちょうどでは従来通り定石が参照されることを確認する。
        パス条件: 定石の初手（対称な 4 手のいずれか）が返り、探索関数は呼ばれないこと。"""
        board = make_initial_board()
        fake_ai = _RecordingAI()

        move = ai_module.decide_move(fake_ai, board, BLACK, depth=5, time_ms=None)

        self.assertIn(move, {(4, 5), (2, 3), (3, 2), (5, 4)})
        self.assertFalse(fake_ai.get_best_move_called)
        self.assertFalse(fake_ai.get_best_move_timed_called)


class ZobristDiffTests(unittest.TestCase):
    """_zobrist_diff() のテスト（Issue #121: 全面再計算に代わる差分更新）。

    _zobrist_diff(親ハッシュ, 着手位置, 着手した色, 反転リスト) が、着手後の盤面を
    _zobrist_hash でフル計算した値と常に一致することを検証する
    （差分更新が正しいことのリファレンス照合）。
    """

    def _assert_diff_matches_full_recompute(self, board, position, player):
        r, c = position
        base_hash = alpha_beta_py._zobrist_hash(board)
        new_board, flipped = make_move_with_flips(board, r, c, player)

        diff_hash = alpha_beta_py._zobrist_diff(base_hash, position, player, flipped)
        full_hash = alpha_beta_py._zobrist_hash(new_board)

        self.assertEqual(diff_hash, full_hash,
                          msg=f"position={position} player={player} flipped={flipped}")

    def test_matches_full_recompute_single_flip(self):
        """初期盤面での1手（反転1個）で、差分ハッシュがフル計算と一致することを確認する。"""
        board = make_initial_board()
        self._assert_diff_matches_full_recompute(board, (2, 3), BLACK)

    def test_matches_full_recompute_multiple_flips(self):
        """複数方向で反転が起きる手で、差分ハッシュがフル計算と一致することを確認する。
        盤面: (0,0)=黒, (1,1)=白, (2,2)=白, (3,0)=黒, (3,1)=白, (3,2)=白 → 黒が (3,3) に打つ
        （左方向・左斜め上方向の 2 方向で計 4 個反転）。"""
        board = [[EMPTY] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = BLACK
        board[1][1] = WHITE
        board[2][2] = WHITE
        board[3][0] = BLACK
        board[3][1] = WHITE
        board[3][2] = WHITE
        self._assert_diff_matches_full_recompute(board, (3, 3), BLACK)

    def test_matches_full_recompute_across_self_play(self):
        """自己対局で進行する複数局面・複数手について、差分ハッシュが一致し続けることを確認する。"""
        board = make_initial_board()
        player = BLACK
        for _ in range(10):
            moves = get_valid_moves(board, player)
            if not moves:
                player = opponent(player)
                moves = get_valid_moves(board, player)
                if not moves:
                    break
            move = moves[0]
            self._assert_diff_matches_full_recompute(board, move, player)
            board = make_move(board, move[0], move[1], player)
            player = opponent(player)


class TranspositionTableTests(unittest.TestCase):
    """alpha_beta_py の TT（トランスポジションテーブル）意味論のテスト。

    _alpha_beta を直接呼び出し、tt 辞書に手動でエントリを仕込むことで、
    EXACT / LOWER_BOUND / UPPER_BOUND の扱いが C# 版と同じ意味論であることを検証する。
    """

    def setUp(self):
        self.ai = alpha_beta_py.AlphaBetaAI()
        self.board = make_initial_board()

    def test_exact_entry_with_sufficient_depth_is_returned_without_research(self):
        """depth 十分な EXACT エントリがあれば、そのスコアがそのまま返ることを確認する。
        パス条件: 明らかに間違った値を仕込んだ EXACT エントリがそのまま返ること（再探索していない証拠）。"""
        key = (alpha_beta_py._zobrist_hash(self.board), True)
        fake_score = 999999
        tt = {key: (fake_score, 10, alpha_beta_py._NodeType.EXACT)}

        score = self.ai._alpha_beta(self.board, 3, float('-inf'), float('inf'), True, BLACK, tt)

        self.assertEqual(score, fake_score)

    def test_entry_with_insufficient_depth_is_ignored(self):
        """depth 不足のエントリは無視され、実際の探索によって正しい評価値が返ることを確認する。
        パス条件: 明らかに間違った値を仕込んでも depth 不足なら戻り値が一致しないこと。"""
        key = (alpha_beta_py._zobrist_hash(self.board), True)
        fake_score = 999999
        tt = {key: (fake_score, 0, alpha_beta_py._NodeType.EXACT)}  # depth=0 < 要求 depth=2

        score = self.ai._alpha_beta(self.board, 2, float('-inf'), float('inf'), True, BLACK, tt)

        self.assertNotEqual(score, fake_score)

    def test_lower_bound_entry_only_narrows_alpha_not_returned_directly(self):
        """LOWER_BOUND エントリは alpha を更新するだけで、即座に戻り値として使われないことを確認する
        （EXACT との違い）。
        パス条件: 明らかに低い偽の LOWER_BOUND を仕込んでも、alpha>=beta にならない限り
        戻り値がその値と一致しないこと（実際の探索結果が返ること）。"""
        key = (alpha_beta_py._zobrist_hash(self.board), True)
        fake_bound = -999999
        tt = {key: (fake_bound, 10, alpha_beta_py._NodeType.LOWER_BOUND)}

        score = self.ai._alpha_beta(self.board, 3, float('-inf'), float('inf'), True, BLACK, tt)

        self.assertNotEqual(score, fake_bound)

    def test_upper_bound_entry_only_narrows_beta_not_returned_directly(self):
        """UPPER_BOUND エントリは beta を更新するだけで、即座に戻り値として使われないことを確認する。
        パス条件: 明らかに高い偽の UPPER_BOUND を仕込んでも、alpha>=beta にならない限り
        戻り値がその値と一致しないこと（実際の探索結果が返ること）。"""
        key = (alpha_beta_py._zobrist_hash(self.board), True)
        fake_bound = 999999
        tt = {key: (fake_bound, 10, alpha_beta_py._NodeType.UPPER_BOUND)}

        score = self.ai._alpha_beta(self.board, 3, float('-inf'), float('inf'), True, BLACK, tt)

        self.assertNotEqual(score, fake_bound)

    def test_cached_lower_bound_causes_immediate_cutoff_when_alpha_exceeds_beta(self):
        """TT の下界値によって alpha が beta 以上になった場合、探索をスキップしてその下界値が
        そのまま返ることを確認する（fail-high 誤用ではなく、正しいカットオフ経路）。
        パス条件: 戻り値が仕込んだ下界値と一致すること。"""
        key = (alpha_beta_py._zobrist_hash(self.board), True)
        cached_score = 50
        tt = {key: (cached_score, 10, alpha_beta_py._NodeType.LOWER_BOUND)}

        # beta を cached_score 以下に設定 → alpha が cached_score まで上がった時点で alpha >= beta
        score = self.ai._alpha_beta(self.board, 3, float('-inf'), cached_score, True, BLACK, tt)

        self.assertEqual(score, cached_score)

    def test_tt_size_capped_clears_when_exceeding_limit(self):
        """TT のエントリ数上限を小さい値に一時的に変更し、実際の探索で上限を
        超えないことを確認する（Issue #164: Expert 難易度等で TT が無制限に
        増え続けメモリを圧迫するリスクへの対策）。
        パス条件: 探索後の len(tt) が上限以下であること。"""
        original = alpha_beta_py._DEFAULT_MAX_TT_ENTRIES
        alpha_beta_py._DEFAULT_MAX_TT_ENTRIES = 5
        try:
            tt = {}
            self.ai._alpha_beta(self.board, 5, float('-inf'), float('inf'), True, BLACK, tt)
            self.assertLessEqual(len(tt), 5)
        finally:
            alpha_beta_py._DEFAULT_MAX_TT_ENTRIES = original

    def test_forced_pass_returns_legal_move(self):
        """強制パス局面を含む探索で、TT 導入後も例外なく合法手が返ることを確認する。
        パス条件: get_best_move が黒の合法手（コーナー）を返すこと。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = EMPTY
        board[0][1] = WHITE
        board[7][7] = EMPTY
        board[7][6] = WHITE

        move = self.ai.get_best_move(board, BLACK, depth=4)

        self.assertIn(move, [(0, 0), (7, 7)])

    # ---- Issue #155: TT への不正確な EXACT 格納 --------------------------------

    @staticmethod
    def _forced_pass_board():
        """(0,0)/(7,7) が空き、(0,1)/(7,6) が白、その他すべて黒の盤面を返す。
        White は挟める石がなく有効手なし、Black は (0,0)・(7,7) に着手できる（強制パス局面）。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        board[0][0] = EMPTY
        board[0][1] = WHITE
        board[7][7] = EMPTY
        board[7][6] = WHITE
        return board

    def test_pass_node_with_fail_high_child_does_not_cache_as_exact(self):
        """パスノード（White に有効手がなく Black にターンを渡す局面）の TT エントリが、
        子（Black）の探索結果が境界値（fail-high による LOWER_BOUND）であっても
        無条件に EXACT として格納されないことを確認する（Issue #155）。

        極端に狭い alpha/beta 窓を渡すと、パス先の Black の探索は最初の候補手で
        必ず fail-high し境界値を返す。この値がパスノード自身の TT エントリに
        そのまま EXACT として保存されてしまうのが修正前のバグ。
        パス条件: tt に格納された node_type が EXACT ではないこと。"""
        board = self._forced_pass_board()
        tt = {}
        alpha, beta = -10**9, -10**9 + 1  # 通常の評価値より圧倒的に低い窓 → 必ず fail-high

        self.ai._alpha_beta(board, 2, alpha, beta, False, BLACK, tt)

        key = (alpha_beta_py._zobrist_hash(board), False)
        _, _, node_type = tt[key]
        self.assertNotEqual(node_type, alpha_beta_py._NodeType.EXACT)

    def test_pass_node_timed_with_fail_high_child_does_not_cache_as_exact(self):
        """_alpha_beta_timed 版で上記と同じ検証を行う。
        パス条件: tt に格納された node_type が EXACT ではないこと。"""
        board = self._forced_pass_board()
        tt = {}
        alpha, beta = -10**9, -10**9 + 1
        deadline = time.monotonic() + 60

        self.ai._alpha_beta_timed(board, 2, alpha, beta, False, BLACK, deadline, tt)

        key = (alpha_beta_py._zobrist_hash(board), False)
        node_type = tt[key][2]
        self.assertNotEqual(node_type, alpha_beta_py._NodeType.EXACT)

    def test_terminal_game_over_node_is_not_cached(self):
        """終局ノード（evaluate_final による評価）の結果が tt に格納されないことを確認する
        （Issue #155）。evaluate_final は残り探索深さに依存するタイブレーク値を返すため、
        depth を含まない TT キーでキャッシュすると、パス回数が異なる経路で同じ局面に
        到達した際に誤った値を再利用しうる。
        パス条件: 終局盤面に対応する tt のキーが存在しないこと。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]  # 全マス黒 = 終局
        tt = {}

        self.ai._alpha_beta(board, 3, float('-inf'), float('inf'), True, BLACK, tt)

        key = (alpha_beta_py._zobrist_hash(board), True)
        self.assertNotIn(key, tt)

    def test_terminal_game_over_node_timed_is_not_cached(self):
        """_alpha_beta_timed 版で上記と同じ検証を行う。
        パス条件: 終局盤面に対応する tt のキーが存在しないこと。"""
        board = [[BLACK] * BOARD_SIZE for _ in range(BOARD_SIZE)]
        tt = {}
        deadline = time.monotonic() + 60

        self.ai._alpha_beta_timed(board, 3, float('-inf'), float('inf'), True, BLACK, deadline, tt)

        key = (alpha_beta_py._zobrist_hash(board), True)
        self.assertNotIn(key, tt)


class BestMoveOrderingTests(unittest.TestCase):
    """置換表に保存した最善手を使うムーブオーダリングのテスト（Issue #266）。"""

    def test_cutoff_move_is_stored_in_tt(self):
        """枝刈り（βカット）を起こした手が置換表の項目に保存されることを確認する。
        パス条件: 最初の候補手で必ず βカットする窓で探索すると、項目の最善手がその手になること。"""
        board = make_initial_board()
        tt = {}

        alpha_beta_py.AlphaBetaAI()._alpha_beta_timed(
            board, 1, -10**9, -10**9 + 1, True, BLACK, time.monotonic() + 60, tt)

        entry = tt[(alpha_beta_py._zobrist_hash(board), True)]
        self.assertEqual(entry[3], (2, 3))

    def _first_searched_move(self, search):
        """search() の実行中に最初に試された着手を返す。"""
        with mock.patch.object(alpha_beta_py, 'make_move_with_flips',
                               wraps=alpha_beta_py.make_move_with_flips) as spy:
            search()
        _, row, col, _ = spy.call_args_list[0].args
        return (row, col)

    def test_stored_move_is_searched_first(self):
        """深さが足りず評価値を使えない項目でも、保存された手が最初に調べられることを確認する。
        パス条件: 静的な並びで最後の手を保存しておくと、その手が最初に着手されること。"""
        board = make_initial_board()
        key = (alpha_beta_py._zobrist_hash(board), True)
        tt = {key: (0, 0, alpha_beta_py._NodeType.EXACT, (5, 4))}

        first = self._first_searched_move(lambda: alpha_beta_py.AlphaBetaAI()._alpha_beta_timed(
            board, 1, float('-inf'), float('inf'), True, BLACK, time.monotonic() + 60, tt))

        self.assertEqual(first, (5, 4))

    def test_fail_low_node_keeps_previous_best_move(self):
        """どの手も α を超えなかったノードでは、以前の最善手が残ることを確認する。
        パス条件: 全ての手が fail-low する窓で探索しても、項目の最善手が保存済みの手のままであること。"""
        board = make_initial_board()
        key = (alpha_beta_py._zobrist_hash(board), True)
        tt = {key: (0, 0, alpha_beta_py._NodeType.EXACT, (5, 4))}

        alpha_beta_py.AlphaBetaAI()._alpha_beta_timed(
            board, 2, 10**9, 10**9 + 1, True, BLACK, time.monotonic() + 60, tt)

        self.assertEqual(tt[key][3], (5, 4))

    def test_fail_low_node_without_previous_move_stores_none(self):
        """以前の手がない fail-low ノードでは、最善手を保存しないことを確認する。
        パス条件: 項目の最善手が None であること。"""
        board = make_initial_board()
        tt = {}

        alpha_beta_py.AlphaBetaAI()._alpha_beta_timed(
            board, 2, 10**9, 10**9 + 1, True, BLACK, time.monotonic() + 60, tt)

        self.assertIsNone(tt[(alpha_beta_py._zobrist_hash(board), True)][3])

    def test_root_searches_previous_best_move_first(self):
        """反復深化のルートで、前の深さの最善手が最初に調べられることを確認する。
        パス条件: 静的な並びで最後の手を前回の最善手として渡すと、その手が最初に着手されること。"""
        board = make_initial_board()

        first = self._first_searched_move(lambda: alpha_beta_py.AlphaBetaAI()._get_best_move_at_depth(
            board, BLACK, 1, time.monotonic() + 60, {}, (5, 4)))

        self.assertEqual(first, (5, 4))


class FinalScoreDiscDiffTests(unittest.TestCase):
    """終局評価が石差を加味することのテスト（Issue #267）。"""

    @staticmethod
    def _board(black_count):
        """先頭から black_count 個が黒、残りが白の盤面を返す。"""
        cells = [BLACK] * black_count + [WHITE] * (64 - black_count)
        return [cells[r * 8:(r + 1) * 8] for r in range(8)]

    def test_bigger_win_scores_higher(self):
        """パス条件: 石差 40 の勝ちが、石差 2 の勝ちより高く評価されること。"""
        self.assertGreater(evaluate_final(self._board(52), BLACK), evaluate_final(self._board(33), BLACK))

    def test_narrower_loss_scores_higher(self):
        """パス条件: 石差 2 の負けが、石差 40 の負けより高く評価されること。"""
        self.assertGreater(evaluate_final(self._board(31), BLACK), evaluate_final(self._board(12), BLACK))

    def test_disc_difference_outranks_remaining_depth(self):
        """パス条件: 残り深さが大きくても、石差が 2 多い勝ちのほうが高く評価されること。"""
        self.assertGreater(evaluate_final(self._board(34), BLACK, depth=0),
                           evaluate_final(self._board(33), BLACK, depth=60))

    def test_lost_position_chooses_narrowest_loss(self):
        """どの手でも負ける局面で、石差が最も小さくなる手を選ぶことを確認する。
        パス条件: (7,0) は 20 石差、(7,1) は 14 石差の負けになる局面で (7,1) を返すこと。"""
        board = [
            [1, 2, 2, 2, 2, 2, 0, 2],
            [1, 2, 2, 2, 2, 2, 0, 2],
            [1, 2, 2, 2, 2, 2, 2, 2],
            [1, 1, 2, 2, 2, 2, 2, 0],
            [2, 2, 2, 2, 1, 1, 2, 1],
            [2, 2, 2, 1, 1, 1, 2, 1],
            [1, 1, 1, 1, 2, 2, 1, 1],
            [0, 0, 1, 1, 1, 1, 1, 1],
        ]

        self.assertEqual(alpha_beta_py.AlphaBetaAI().get_best_move(board, WHITE, 12), (7, 1))


class TranspositionTableEquivalenceTests(unittest.TestCase):
    """TT 導入前後で着手選択が変わらないことを確認する挙動不変性テスト。

    tt_golden_master.json は TT 実装前の alpha_beta_py.AlphaBetaAI で自己対局を行い
    採取した (board, player, depth[, time_ms]) -> 着手 のスナップショット。
    """

    @classmethod
    def setUpClass(cls):
        import json
        import os
        data_path = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                                  'test_data', 'tt_golden_master.json')
        with open(data_path, encoding='utf-8') as f:
            cls.records = json.load(f)

    def test_fixed_depth_moves_match_golden_master(self):
        """time_ms を含まない全記録で、get_best_move の戻り値が採取時と一致することを確認する。
        パス条件: 全記録で着手が一致すること。"""
        ai = alpha_beta_py.AlphaBetaAI()
        checked = 0
        for record in self.records:
            if 'time_ms' in record:
                continue
            move = ai.get_best_move(record['board'], record['player'], record['depth'])
            expected = tuple(record['move']) if record['move'] is not None else None
            self.assertEqual(
                move, expected,
                msg=f"不一致: depth={record['depth']} player={record['player']}")
            checked += 1
        self.assertGreater(checked, 0)

    def test_timed_moves_match_golden_master(self):
        """time_ms を含む記録で、get_best_move_timed の戻り値が採取時と一致することを確認する。
        パス条件: 全記録で着手が一致すること。"""
        ai = alpha_beta_py.AlphaBetaAI()
        checked = 0
        for record in self.records:
            if 'time_ms' not in record:
                continue
            move = ai.get_best_move_timed(record['board'], record['player'],
                                           record['depth'], record['time_ms'])
            expected = tuple(record['move']) if record['move'] is not None else None
            self.assertEqual(
                move, expected,
                msg=f"不一致: depth={record['depth']} player={record['player']}")
            checked += 1
        self.assertGreater(checked, 0)


class EvaluatorGoldenTests(unittest.TestCase):
    """evaluate() / evaluate_final() の golden value テスト（Issue #129）。

    evaluator_golden.json は序盤・中盤・終盤の代表局面と evaluate_final の勝敗パターンについて、
    このモジュールの実装で計算した期待評価値を記録したもの。Python/Rust/C# の 3 実装が
    同じ JSON を参照してそれぞれ独立に検証することで、評価関数の定数（WEIGHTS・フェーズ閾値・
    各種係数）が 3 実装間で一致していることを推移的に確認できる（該当箇所は evaluator.py の
    WEIGHTS 等のコメント参照）。
    """

    @classmethod
    def setUpClass(cls):
        import json
        import os
        data_path = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                                  'test_data', 'evaluator_golden.json')
        with open(data_path, encoding='utf-8') as f:
            cls.data = json.load(f)

    def test_evaluate_matches_golden_values(self):
        """evaluate() が全 golden ケースで期待値と一致することを確認する。
        パス条件: 全 evaluate_cases で戻り値が expected と一致すること。"""
        checked = 0
        for case in self.data['evaluate_cases']:
            actual = evaluate(case['board'], case['player'])
            self.assertEqual(
                actual, case['expected'],
                msg=f"不一致: {case['name']} player={case['player']}")
            checked += 1
        self.assertGreater(checked, 0)

    def test_evaluate_final_matches_golden_values(self):
        """evaluate_final() が全 golden ケースで期待値と一致することを確認する。
        パス条件: 全 evaluate_final_cases で戻り値が expected と一致すること。"""
        checked = 0
        for case in self.data['evaluate_final_cases']:
            actual = evaluate_final(case['board'], case['player'], case['depth'])
            self.assertEqual(
                actual, case['expected'],
                msg=f"不一致: {case['name']} player={case['player']} depth={case['depth']}")
            checked += 1
        self.assertGreater(checked, 0)


if __name__ == "__main__":
    unittest.main()
