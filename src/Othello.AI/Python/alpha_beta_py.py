"""
alpha_beta_py.py - アルファベータ法によるオセロ AI（純 Python 実装 / フォールバック）

Rust 拡張モジュール othello_ai_rust が利用できない環境向けのフォールバック実装。
alpha_beta.py（シム）が Rust 拡張の import に失敗したとき、このモジュールの
AlphaBetaAI が使用される。挙動は Rust 実装と厳密に一致させてある。

アルゴリズム概要:
    1. 現在の盤面から有効手を列挙し、位置重みで事前ソート（ムーブオーダリング）する
    2. 各手を試して alpha-beta 探索を再帰的に行い、最善手を選択する
    3. パスが必要な場合はプレイヤーを入れ替えて同じ深さを続ける
    4. 終局（両者パス）または depth=0 で評価関数を呼び出す
"""

import random
import time
from enum import IntEnum

from board import (
    BOARD_SIZE,
    EMPTY,
    get_valid_moves,
    has_any_valid_move,
    has_valid_cell_values,
    make_move_with_flips,
    opponent,
)
from evaluator import WEIGHTS, evaluate, evaluate_final


class _TimeoutError(Exception):
    """反復深化探索の時間制限超過を通知する内部例外。AlphaBetaAI 内でのみ使用する。"""


class _NodeType(IntEnum):
    """トランスポジションテーブル（TT）のエントリ種別。C# 版 AlphaBetaAI.NodeType と同じ意味論。"""
    EXACT = 0        # αβ窓内の正確値
    LOWER_BOUND = 1  # βカット（fail-high）で得た下界値
    UPPER_BOUND = 2  # αを改善できなかった（fail-low）上界値


# TT のエントリ数上限の既定値。Expert 難易度（探索深さ12・時間制限15秒）のように探索空間が
# 大きいケースでは無制限に増え続けるとメモリ圧迫のリスクがあるため、上限に到達したら全クリア
# する（Issue #164）。TT はあくまで探索高速化のためのキャッシュであり、クリアしても探索結果の
# 正しさには影響しない（再計算が発生するだけ）。C# 版 DefaultMaxTranspositionTableEntries と同じ値。
_DEFAULT_MAX_TT_ENTRIES = 2_000_000


def _store_entry(tt, key, entry, max_entries=None):
    """TT へエントリを格納する。エントリ数が上限に達している場合は全クリアしてから格納する。
    max_entries を省略した場合はモジュールレベルの _DEFAULT_MAX_TT_ENTRIES を都度参照する
    （テストでモジュール属性を書き換えて上限を一時的に変更できるようにするため、
    デフォルト引数として束縛せずここで動的に参照する）。"""
    if max_entries is None:
        max_entries = _DEFAULT_MAX_TT_ENTRIES
    if len(tt) >= max_entries:
        tt.clear()
    tt[key] = entry


def _move_to_front(moves, move):
    """move が候補にあれば先頭へ移す。残りの順序（位置重み順）は保つ。"""
    if move in moves:
        moves.remove(move)
        moves.insert(0, move)


# Zobrist ハッシュ用の乱数テーブル。固定シードでモジュール読み込み時に 1 回だけ生成する。
# board[r][c] の値（0=Empty, 1=Black, 2=White）がそのまま添字になる。
# 暗号用途ではなく、C#/Rust 版と同一ハッシュ列を得るための決定論的乱数のため nosec。
_zobrist_rng = random.Random(42)  # nosec B311
_ZOBRIST = [[[_zobrist_rng.getrandbits(64) for _ in range(3)] for _ in range(BOARD_SIZE)]
            for _ in range(BOARD_SIZE)]


def _zobrist_hash(board):
    """
    盤面のみをハッシュ化した整数を返す（手番はハッシュに含めない）。
    TT のキーは (このハッシュ, is_maximizing) のタプルとし、手番の区別はそちらで行う。

    Args:
        board (list[list[int]]): 現在の盤面

    Returns:
        int: 盤面のハッシュ値
    """
    h = 0
    for r in range(BOARD_SIZE):
        for c in range(BOARD_SIZE):
            h ^= _ZOBRIST[r][c][board[r][c]]
    return h


def _zobrist_diff(base_hash, position, player, flipped):
    """
    着手前の盤面ハッシュ（base_hash）から、着手後の盤面ハッシュを差分（XOR）更新で計算する。

    着手 1 手による盤面の差分は「着手位置が EMPTY→player に変わる」ことと
    「flipped の各マスが 相手色→player に変わる」ことのみのため、
    _zobrist_hash による O(64) の全面再計算をせず O(1 + len(flipped)) で求められる
    （XOR は自身が逆演算のため、旧値を XOR で打ち消してから新値を XOR すれば更新になる。Issue #121）。

    Args:
        base_hash (int): 着手前の盤面の Zobrist ハッシュ（_zobrist_hash または本関数の戻り値）
        position (tuple[int, int]): 着手した座標 (row, col)
        player (int): 着手したプレイヤーの色
        flipped (list[tuple[int, int]]): 着手によって反転された座標のリスト

    Returns:
        int: 着手後の盤面の Zobrist ハッシュ（_zobrist_hash(着手後の盤面) と常に一致する）
    """
    r, c = position
    h = base_hash ^ _ZOBRIST[r][c][EMPTY] ^ _ZOBRIST[r][c][player]

    opp = opponent(player)
    for fr, fc in flipped:
        h ^= _ZOBRIST[fr][fc][opp] ^ _ZOBRIST[fr][fc][player]

    return h


def _validate_board(board):
    """
    盤面のセル値を検証する（get_best_move / get_best_move_timed の入口で 1 回だけ呼ぶ）。
    探索中の全ノードで検証すると O(64) の走査コストが毎回かかるため、
    Rust 版（validate_request）と同様にエントリポイントでの一括検証とする。

    Raises:
        ValueError: セル値が EMPTY(0)/BLACK(1)/WHITE(2) 以外を含む場合
                    （Issue #116: 負値は Python の負インデックス wraparound で
                    例外にならず誤ったハッシュを使ってしまうため、事前に弾く）
    """
    if not has_valid_cell_values(board):
        raise ValueError(
            "board contains an invalid cell value; each cell must be EMPTY(0), BLACK(1), or WHITE(2).")


class AlphaBetaAI:
    """
    アルファベータ法でオセロの最善手を探索する AI クラス。
    インスタンスは状態を持たないため、複数ゲームで使い回せる。
    """

    def get_best_move(self, board, player, depth):
        """
        指定した盤面・プレイヤー・探索深さで最善手を返す。
        有効手がない場合は None を返す（呼び出し元でパス処理が必要）。

        Args:
            board (list[list[int]]): 現在の盤面
            player (int): AI が担当するプレイヤーの色
            depth (int): アルファベータ探索の最大深さ

        Returns:
            tuple[int, int] | None: 最善手の (row, col)、有効手なしの場合は None

        Raises:
            ValueError: board に不正なセル値が含まれる場合
        """
        _validate_board(board)
        moves = get_valid_moves(board, player)
        if not moves:
            return None  # 有効手なし → 呼び出し元でパス処理を行う
        if len(moves) == 1:
            return moves[0]  # 合法手が 1 つなら探索しても結果は変わらない（Issue #265）

        # ムーブオーダリング: コーナーや辺など位置重みが高い手を先に探索することで
        # アルファベータの枝刈り効率を向上させる
        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)

        best_move  = moves[0]  # デフォルトとして最初の候補を設定する
        best_score = float('-inf')
        alpha      = float('-inf')
        beta       = float('inf')
        # TT はこの呼び出し（1 回の探索）専用。呼び出しをまたいで永続化しない
        # （C# 版 GetBestMoveFixedDepth と同じ設計。メモリ上限や eviction が不要になる）。
        tt = {}
        # ルート盤面のハッシュは 1 回だけフル計算し、以降は各候補手について
        # _zobrist_diff で差分更新する（Issue #121）。
        root_hash = _zobrist_hash(board)

        # 各候補手についてアルファベータ探索を実行し、最もスコアが高い手を選ぶ
        for move in moves:
            new_board, flipped = make_move_with_flips(board, move[0], move[1], player)
            new_hash = _zobrist_diff(root_hash, move, player, flipped)
            # player は最大化側なので次の階層は最小化（is_maximizing=False）
            score = self._alpha_beta(new_board, depth - 1, alpha, beta, False, player, tt, new_hash)
            if score > best_score:
                best_score = score
                best_move  = move
            # alpha を更新してこれより悪い手の探索をスキップする
            alpha = max(alpha, best_score)

        return best_move

    def get_candidate_moves(self, board, player, depth, margin):
        """
        評価値が「最善 − margin」以上の手を、位置重み順にすべて返す（Issue #268）。
        この中から 1 手を選ぶのは呼び出し側で、探索自体は決定的なまま（parity を保つ）。

        Args:
            board (list[list[int]]): 現在の盤面
            player (int): AI が担当するプレイヤーの色
            depth (int): アルファベータ探索の最大深さ
            margin (int): 最善手との評価値の差をどこまで許すか（0 以上）

        Returns:
            list[tuple[int, int]]: 候補手。有効手がない場合は空リスト

        Raises:
            ValueError: board に不正なセル値が含まれる場合
        """
        _validate_board(board)
        moves = get_valid_moves(board, player)
        if len(moves) <= 1:
            return moves

        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)

        scored = []
        best_score = float('-inf')
        alpha = float('-inf')
        tt = {}
        root_hash = _zobrist_hash(board)

        for move in moves:
            new_board, flipped = make_move_with_flips(board, move[0], move[1], player)
            new_hash = _zobrist_diff(root_hash, move, player, flipped)
            score = self._alpha_beta(new_board, depth - 1, alpha, float('inf'), False, player, tt, new_hash)
            scored.append((move, score))
            best_score = max(best_score, score)
            # 候補になりうる手の評価値が上限値でなく正確な値になるよう、margin の分だけ窓を広げる。
            # 評価値は整数のため、さらに 1 引けば「ちょうど margin 差」の手も正確に求まる
            alpha = best_score - margin - 1

        return [move for move, score in scored if score >= best_score - margin]

    def get_best_move_timed(self, board, player, max_depth, time_ms):
        """
        反復深化探索（Iterative Deepening）で最善手を返す。
        深さ 1 から max_depth まで繰り返し探索し、time_ms を超えた時点で
        最後に完了した深さの結果を返す。

        Args:
            board (list[list[int]]): 現在の盤面
            player (int): AI が担当するプレイヤーの色
            max_depth (int): 反復深化の最大深さ
            time_ms (int): 時間制限（ミリ秒）

        Returns:
            tuple[int, int] | None: 最善手の (row, col)、有効手なしの場合は None

        Raises:
            ValueError: board に不正なセル値が含まれる場合
        """
        _validate_board(board)
        moves = get_valid_moves(board, player)
        if not moves:
            return None
        if len(moves) == 1:
            return moves[0]  # 合法手が 1 つなら反復深化を回さない（Issue #265）

        # Rust 版（best_move_timed）と一致させるため、deadline 設定前にソートして初期値を決める。
        # ソート前の moves[0]（行優先の先頭）は重みが最大とは限らないため、
        # 時間切れで深さ 1 の探索が完了しない場合でもムーブオーダリング後の最良手が返るようにする。
        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
        deadline  = time.monotonic() + time_ms / 1000.0
        best_move = moves[0]  # ソート後の先頭（最大重みの手）を初期フォールバックとする
        previous_best = None  # 前の深さの最善手。次の深さで最初に探索する（Issue #266）

        # 反復深化の全深さで 1 つの TT を使い回す（Issue #121）。
        # TT の各エントリは自身の残り探索深さを保持し、参照時に cached_depth >= depth で
        # 十分な深さかどうかを判定しているため、深さをまたいで使い回しても意味論は変わらない
        # （より深い探索の結果が同じキーに後から上書きされるだけ）。
        tt = {}

        for depth in range(1, max_depth + 1):
            if time.monotonic() >= deadline:
                break
            try:
                result = self._get_best_move_at_depth(board, player, depth, deadline, tt, previous_best)
                if result is not None:
                    best_move = previous_best = result
            except _TimeoutError:
                # 探索途中でタイムアウト → 最後に完了した深さの結果を返す
                break

        return best_move

    def _get_best_move_at_depth(self, board, player, depth, deadline, tt, first_move=None):
        """指定した深さで最善手を探索する（時間切れ時は _TimeoutError を送出）。
        tt は呼び出し元（get_best_move_timed）が反復深化の全深さで使い回す TT。"""
        moves = get_valid_moves(board, player)
        if not moves:
            return None

        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
        _move_to_front(moves, first_move)

        best_move  = moves[0]
        best_score = float('-inf')
        alpha      = float('-inf')
        beta       = float('inf')
        # ルート盤面のハッシュは 1 回だけフル計算し、以降は各候補手について
        # _zobrist_diff で差分更新する（Issue #121）。
        root_hash = _zobrist_hash(board)

        for move in moves:
            new_board, flipped = make_move_with_flips(board, move[0], move[1], player)
            new_hash = _zobrist_diff(root_hash, move, player, flipped)
            score = self._alpha_beta_timed(new_board, depth - 1, alpha, beta, False, player, deadline, tt, new_hash)
            if score > best_score:
                best_score = score
                best_move  = move
            alpha = max(alpha, best_score)

        return best_move

    def _alpha_beta_timed(self, board, depth, alpha, beta, is_maximizing, ai_player, deadline, tt, board_hash=None):
        """時間制限付きアルファベータ探索（時間切れ時は _TimeoutError を送出）。
        tt（トランスポジションテーブル）参照ロジックは _alpha_beta と同一。

        board_hash は呼び出し元が _zobrist_diff で差分計算した board のハッシュ値（Issue #121）。
        探索の再帰呼び出しは常に指定する。省略時（None）は _zobrist_hash でフル計算する
        フォールバックで、ホワイトボックステストなど board のみを渡す呼び出し向け。"""
        if time.monotonic() >= deadline:
            raise _TimeoutError

        h = board_hash if board_hash is not None else _zobrist_hash(board)
        key = (h, is_maximizing)
        entry = tt.get(key)
        tt_move = None  # 前の深さで保存した最善手（Issue #266）
        if entry is not None:
            cached_score, cached_depth, node_type, tt_move = entry
            if cached_depth >= depth:
                if node_type == _NodeType.EXACT:
                    return cached_score
                elif node_type == _NodeType.LOWER_BOUND:
                    alpha = max(alpha, cached_score)
                elif node_type == _NodeType.UPPER_BOUND:
                    beta = min(beta, cached_score)
                if alpha >= beta:
                    return cached_score

        if depth == 0:
            value = evaluate(board, ai_player)
            _store_entry(tt, key, (value, depth, _NodeType.EXACT, tt_move))
            return value

        current = ai_player if is_maximizing else opponent(ai_player)
        # moves が空のときだけ相手の有効手有無を確認する（Rust 版と同じ遅延評価。
        # moves が非空なら opp の有効手は判定に使わないため無条件生成をやめる。Issue #119）。
        moves = get_valid_moves(board, current)

        if not moves:
            if not has_any_valid_move(board, opponent(current)):
                # 両者ともに有効手がない → 終局（残り depth を渡して早い決着を選好させる）。
                # evaluate_final は depth 依存のタイブレーク値を返すが、TT キーは depth を
                # 含まないため、パス回数が異なる経路で同じ局面に到達すると誤った値を
                # 再利用しうる（Issue #155）。そのため終局ノードは tt に格納しない。
                return evaluate_final(board, ai_player, depth)

            # 現在のプレイヤーに有効手がない → パス（相手にターンを渡す）
            # 盤面自体は変わらないため、ハッシュも h をそのまま渡す（再計算不要）。
            # 子の呼び出しは同じ alpha/beta 窓をそのまま引き継ぐため、子側で fail-high/
            # fail-low が起きれば境界値を返しうる。無条件に EXACT とすると不正確な値を
            # 正確値として再利用してしまうため、通常の分岐ノードと同じ判定式を使う
            # （Issue #155）。
            value = self._alpha_beta_timed(board, depth - 1, alpha, beta, not is_maximizing, ai_player, deadline, tt, h)
            node_type = (_NodeType.UPPER_BOUND if value <= alpha
                         else _NodeType.LOWER_BOUND if value >= beta
                         else _NodeType.EXACT)
            _store_entry(tt, key, (value, depth, node_type, None))
            return value

        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
        _move_to_front(moves, tt_move)
        original_alpha = alpha
        original_beta  = beta
        node_best_move = None

        if is_maximizing:
            value = float('-inf')
            for move in moves:
                new_board, flipped = make_move_with_flips(board, move[0], move[1], current)
                new_hash = _zobrist_diff(h, move, current, flipped)
                score = self._alpha_beta_timed(new_board, depth - 1, alpha, beta, False, ai_player, deadline, tt, new_hash)
                if score > value:
                    value, node_best_move = score, move
                alpha = max(alpha, value)
                if alpha >= beta:
                    break
        else:
            value = float('inf')
            for move in moves:
                new_board, flipped = make_move_with_flips(board, move[0], move[1], current)
                new_hash = _zobrist_diff(h, move, current, flipped)
                score = self._alpha_beta_timed(new_board, depth - 1, alpha, beta, True, ai_player, deadline, tt, new_hash)
                if score < value:
                    value, node_best_move = score, move
                beta = min(beta, value)
                if alpha >= beta:
                    break

        # node_type の判定は退避しておいた original_alpha/original_beta と比較する
        # （ループ内で更新された alpha/beta と比較すると fail-high/fail-low の境界値を
        # 誤って Exact 扱いしてしまうバグになる）。
        node_type = (_NodeType.UPPER_BOUND if value <= original_alpha
                     else _NodeType.LOWER_BOUND if value >= original_beta
                     else _NodeType.EXACT)
        # どの手も窓を改善しなかった場合、node_best_move は「ましに見えた手」でしかないため
        # 以前の深さの最善手を残す。
        failed = value <= original_alpha if is_maximizing else value >= original_beta
        _store_entry(tt, key, (value, depth, node_type, tt_move if failed else node_best_move))
        return value

    def _alpha_beta(self, board, depth, alpha, beta, is_maximizing, ai_player, tt, board_hash=None):
        """
        アルファベータ探索の再帰関数。
        is_maximizing=True の場合は AI 側（最大化）、False の場合は相手側（最小化）として動作する。

        Args:
            board (list[list[int]]): 現在の盤面
            depth (int): 残りの探索深さ
            alpha (float): アルファ値（最大化側の下限）
            beta (float): ベータ値（最小化側の上限）
            is_maximizing (bool): True = 最大化プレイヤー（AI）のターン
            ai_player (int): AI が担当するプレイヤーの色（再帰全体で変わらない）
            tt (dict): トランスポジションテーブル。呼び出し元の get_best_move が1回の探索用に
                新規作成したものをそのまま渡す（呼び出しをまたいで永続化しない）。
                キーは (盤面の Zobrist ハッシュ, is_maximizing)、値は (score, depth, _NodeType)。
            board_hash (int | None): 呼び出し元が _zobrist_diff で差分計算した board のハッシュ値
                （Issue #121）。探索の再帰呼び出しは常に指定する。省略時（None）は
                _zobrist_hash でフル計算するフォールバックで、ホワイトボックステストなど
                board のみを渡す呼び出し向け。

        Returns:
            float: この局面の評価値
        """
        # TT 参照: 十分な深さで探索済みのエントリがあれば再探索を省略する
        # （C# 版 AlphaBetaAI.AlphaBeta と同じ順序・意味論）。
        h = board_hash if board_hash is not None else _zobrist_hash(board)
        key = (h, is_maximizing)
        entry = tt.get(key)
        if entry is not None:
            cached_score, cached_depth, node_type = entry
            if cached_depth >= depth:
                if node_type == _NodeType.EXACT:
                    return cached_score
                elif node_type == _NodeType.LOWER_BOUND:
                    alpha = max(alpha, cached_score)
                elif node_type == _NodeType.UPPER_BOUND:
                    beta = min(beta, cached_score)
                if alpha >= beta:
                    return cached_score

        # 深さ 0 に達した場合は評価関数で現在の盤面を評価する
        # get_valid_moves より前に判定することで、リーフノードでの無駄な手生成を回避する
        if depth == 0:
            value = evaluate(board, ai_player)
            _store_entry(tt, key, (value, depth, _NodeType.EXACT))
            return value

        # 現在のターンのプレイヤーを決定する
        current = ai_player if is_maximizing else opponent(ai_player)
        # moves が空のときだけ相手の有効手有無を確認する（Rust 版と同じ遅延評価。
        # moves が非空なら相手の有効手は判定に使わないため無条件生成をやめる。Issue #119）。
        moves = get_valid_moves(board, current)

        if not moves:
            if not has_any_valid_move(board, opponent(current)):
                # 両者ともに有効手がない場合は終局 → 終局評価を返す
                # 残り depth を渡して「早い決着」を選好させる。
                # evaluate_final は depth 依存のタイブレーク値を返すが、TT キーは depth を
                # 含まないため、パス回数が異なる経路で同じ局面に到達すると誤った値を
                # 再利用しうる（Issue #155）。そのため終局ノードは tt に格納しない。
                return evaluate_final(board, ai_player, depth)

            # 現在のプレイヤーに有効手がない → パス（相手にターンを渡す）
            # パスも 1 手消費するため depth - 1 を渡す。is_maximizing を反転して相手ターンを表現する。
            # 子の呼び出しは同じ alpha/beta 窓をそのまま引き継ぐため、子側で fail-high/fail-low が
            # 起きれば境界値を返しうる。無条件に Exact とすると不正確な値を正確値として
            # 再利用してしまうため、通常の分岐ノードと同じ判定式を使う（Issue #155）。
            # 盤面自体は変わらないため、ハッシュも h をそのまま渡す（再計算不要）。
            value = self._alpha_beta(board, depth - 1, alpha, beta, not is_maximizing, ai_player, tt, h)
            node_type = (_NodeType.UPPER_BOUND if value <= alpha
                         else _NodeType.LOWER_BOUND if value >= beta
                         else _NodeType.EXACT)
            _store_entry(tt, key, (value, depth, node_type))
            return value

        # ムーブオーダリング: 再帰内でも位置重みで手をソートして枝刈り効率を向上させる
        moves.sort(key=lambda m: WEIGHTS[m[0]][m[1]], reverse=True)
        # node_type 判定用に窓の元の値を退避する（ループ内で alpha/beta が更新されるため）。
        original_alpha = alpha
        original_beta  = beta

        if is_maximizing:
            # 最大化プレイヤー（AI）のターン: できるだけ高い評価値を選ぶ
            value = float('-inf')
            for move in moves:
                new_board, flipped = make_move_with_flips(board, move[0], move[1], current)
                new_hash = _zobrist_diff(h, move, current, flipped)
                value = max(value, self._alpha_beta(new_board, depth - 1, alpha, beta, False, ai_player, tt, new_hash))
                alpha = max(alpha, value)
                if alpha >= beta:
                    # ベータカット: 最小化側がすでにこれより小さい値を持っているため探索不要
                    break
        else:
            # 最小化プレイヤー（相手）のターン: できるだけ低い評価値を選ぶ
            value = float('inf')
            for move in moves:
                new_board, flipped = make_move_with_flips(board, move[0], move[1], current)
                new_hash = _zobrist_diff(h, move, current, flipped)
                value = min(value, self._alpha_beta(new_board, depth - 1, alpha, beta, True, ai_player, tt, new_hash))
                beta = min(beta, value)
                if alpha >= beta:
                    # アルファカット: 最大化側がすでにこれより大きい値を持っているため探索不要
                    break

        # node_type の判定は退避しておいた original_alpha/original_beta と比較する
        # （ループ内で更新された alpha/beta と比較すると fail-high/fail-low の境界値を
        # 誤って Exact 扱いしてしまうバグになる。C# 版のコメントに残る F2 と同種のバグ）。
        node_type = (_NodeType.UPPER_BOUND if value <= original_alpha
                     else _NodeType.LOWER_BOUND if value >= original_beta
                     else _NodeType.EXACT)
        _store_entry(tt, key, (value, depth, node_type))
        return value
