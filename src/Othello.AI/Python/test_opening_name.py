"""test_opening_name.py - 定石名の決め方と ai.py の応答（Issue #268 項目3）のテスト"""

import json
import os
import subprocess  # nosec B404
import sys
import unittest

import opening_book


def position_before(moves, transform=None):
    """moves の最後の手を打つ直前の (盤面, 手番, 最後の手) を返す。"""
    transform = transform or opening_book._identity
    board = opening_book._initial_board()
    player = opening_book.BLACK
    for notation in moves[:-1]:
        r, c = transform(*opening_book._notation_to_rc(notation))
        board = opening_book.make_move(board, r, c, player)
        player = opening_book.opponent(player)
    return board, player, transform(*opening_book._notation_to_rc(moves[-1]))


class OpeningNameTests(unittest.TestCase):
    """着手後の局面から定石名を決めるルールのテスト"""

    def test_name_of_line_ending_at_the_position(self):
        """手順が終わる局面では、その定石名が返る（他の定石も通る局面でも）。
        パス条件: 対称変換した 4 通りすべてで "対角定石" になること。"""
        for transform in opening_book._SYMMETRY_TRANSFORMS:
            board, player, move = position_before(["f5", "d6", "c5", "f4"], transform)
            self.assertEqual(opening_book.name_for(board, player, move), "対角定石")

    def test_name_of_the_only_line_passing_the_position(self):
        """手順の途中でも、通る定石が 1 つだけならその定石名が返る。
        パス条件: f5 d6 c3 の局面が "虎定石" になること。"""
        board, player, move = position_before(["f5", "d6", "c3"])
        self.assertEqual(opening_book.name_for(board, player, move), "虎定石")

    def test_no_name_when_several_lines_pass_the_position(self):
        """複数の定石が通り、どれも終わらない局面では名前を返さない。定石にない局面も同じ。
        パス条件: 初手 f5 の局面と、定石にない f5 d6 c4 の局面が None になること。"""
        for moves in (["f5"], ["f5", "d6", "c4"]):
            board, player, move = position_before(moves)
            self.assertIsNone(opening_book.name_for(board, player, move), moves)


class OpeningResponseTests(unittest.TestCase):
    """ai.py の応答に定石名が含まれる条件のテスト"""

    def _ask(self, moves, depth):
        """moves の最後の手を打つ直前の局面を ai.py に送り、応答を返す。"""
        board, player, _ = position_before(moves)
        request = json.dumps({'board': board, 'player': player, 'depth': depth})
        directory = os.path.dirname(os.path.abspath(__file__))
        result = subprocess.run(  # nosec B603
            [sys.executable, '-u', os.path.join(directory, 'ai.py')],
            input=request + '\n', capture_output=True, text=True,
            encoding='utf-8', cwd=directory, timeout=60, check=True)
        return json.loads(result.stdout.splitlines()[-1])

    def test_response_has_opening_name_for_book_move(self):
        """定石の手を返すときは、応答に定石名が含まれる。
        パス条件: 虎定石の 3 手目を打つ局面（候補は定石のみ）で、深さ 5 の応答の opening が
        返った手に対応する定石名と一致すること。"""
        board, player, _ = position_before(["f5", "d6", "c3", "d3", "c4"])
        response = self._ask(["f5", "d6", "c3", "d3", "c4"], depth=5)
        self.assertEqual(response.get('opening'), "虎定石")
        self.assertEqual((response['row'], response['col']), opening_book.lookup(board, player))

    def test_response_has_no_opening_name_without_book(self):
        """定石を使わない難易度の応答には定石名を含めない。
        パス条件: 同じ局面の深さ 2 の応答に opening キーがないこと。"""
        response = self._ask(["f5", "d6", "c3", "d3", "c4"], depth=2)
        self.assertIn('row', response)
        self.assertNotIn('opening', response)


if __name__ == '__main__':
    unittest.main()
