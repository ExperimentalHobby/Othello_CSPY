"""
ai.py - Python AI エントリポイント

C# の PythonSubprocessAI から stdin 経由で JSON リクエストを受け取り、
アルファベータ探索で最善手を計算して stdout に JSON で返す。

IPC プロトコル（改行区切り JSON）:
    リクエスト: {"board": [[int,...]], "player": int, "depth": int, "time_ms": int|null,
                 "random_margin": int|null}
        board   : 8×8 の int 配列（0=Empty, 1=Black, 2=White）
        player  : AI が担当するプレイヤーの色（1=Black, 2=White）
        depth   : アルファベータ探索の最大深さ（DifficultyLevel に応じて C# 側が設定）
        time_ms : 反復深化の制限時間（ms）。Hard=8000、Easy/Normal=null（固定深さ探索）
        random_margin : 最善手との評価値の差がこの値以内の手からランダムに選ぶ。
                        Beginner/Easy/Medium=10、Hard/Expert=null（常に最善手）

    レスポンス（成功）: {"row": int, "col": int, "opening": str}
        opening : 着手後の局面の定石名。定石を使う難易度（depth >= 5）で名前が定まる場合のみ含める
    レスポンス（エラー）: {"error": string}

プロセスのライフサイクル:
    C# が起動 → stdin が閉じられるまでリクエストを処理し続ける → 自然終了
"""

import json
import random
import sys

import alpha_beta
import opening_book
from alpha_beta import AlphaBetaAI

# 定石を参照する最低探索深さ（DifficultyLevel.Medium 相当。C# 側 GetSearchDepth() と対応）。
# IPC では難易度そのものではなく depth のみが渡されるため、深さを難易度の代理指標として使う。
# これ未満（Beginner=1 / Easy=2）では定石を参照せず、常に通常の探索にフォールバックする。
_MIN_OPENING_BOOK_DEPTH = 5


def decide_move(ai, board, player, depth, time_ms, random_margin=None, rng=random):
    """
    難易度が Medium 相当（depth >= 5）以上の場合のみ定石（Opening Book）を優先的に参照し、
    それ以外（定石を参照しない、またはヒットしない）場合は通常の探索にフォールバックする。

    Beginner/Easy でも定石を無条件に参照すると、低難易度を選んだユーザーが期待する
    「弱い AI」の体験と序盤の強さに乖離が生じるため、低難易度では定石を参照しない（Issue #161）。

    Args:
        ai: get_best_move / get_best_move_timed / get_candidate_moves を持つ AI インスタンス
        board (list[list[int]]): 現在の盤面
        player (int): 手番のプレイヤーの色
        depth (int): アルファベータ探索の最大深さ
        time_ms (int | None): 反復深化の制限時間（ms）。None の場合は固定深さ探索
        random_margin (int | None): 固定深さ探索で、最善手との評価値の差がこの値以内の手から
            ランダムに選ぶ。None の場合は常に最善手
        rng: 候補を選ぶ乱数生成器

    Returns:
        tuple[int, int] | None: 着手 (row, col)、有効手なしの場合は None
    """
    if depth >= _MIN_OPENING_BOOK_DEPTH:
        book_move = opening_book.lookup(board, player)
        if book_move is not None:
            return book_move

    if time_ms is not None:
        return ai.get_best_move_timed(board, player, depth, time_ms)
    if random_margin is not None:
        candidates = ai.get_candidate_moves(board, player, depth, random_margin)
        return rng.choice(candidates) if candidates else None  # nosec B311
    return ai.get_best_move(board, player, depth)


def main():
    """
    stdin を 1 行ずつ読み込んで AI を実行し、結果を stdout に書き出すメインループ。
    stdin が閉じられると for ループが終了し、プロセスが正常終了する。
    """
    # stdin を utf-8-sig モードに再設定して BOM（﻿）を自動除去する。
    # C# 側の Encoding.UTF8 が BOM を先行送信した場合でも正しく処理できる。
    try:
        sys.stdin.reconfigure(encoding='utf-8-sig')
    except AttributeError:
        pass  # Python 3.7 未満では reconfigure が存在しない（3.8+ では常に利用可能）

    # 起動直後にバックエンド種別をハンドシェイクとして出力する。
    # C# の PythonSubprocessAI がこの 1 行を読んで EngineName を確定させる。
    print(json.dumps({'backend': alpha_beta.BACKEND}), flush=True)

    # AlphaBetaAI はステートレスなので 1 インスタンスで全リクエストを処理できる
    ai = AlphaBetaAI()

    for line in sys.stdin:
        line = line.strip()
        if not line:
            # 空行は無視する（パイプ経由での改行コードの差異に対応）
            continue

        try:
            # JSON リクエストを解析してパラメータを取り出す
            req    = json.loads(line)
            # 必須フィールドの存在チェック（KeyError より明確なエラーを返す）
            if 'board' not in req or 'player' not in req or 'depth' not in req:
                missing = [k for k in ('board', 'player', 'depth') if k not in req]
                raise ValueError(f"Missing required fields: {missing}")
            board   = req['board']           # 8×8 の int 配列
            player  = req['player']          # 1=Black, 2=White
            depth   = req['depth']           # 探索深さ
            time_ms = req.get('time_ms')     # Hard 時のみ設定される（None=固定深さ探索）

            if not isinstance(depth, int) or depth < 1:
                raise ValueError(f"depth must be an integer >= 1, got {depth!r}")

            random_margin = req.get('random_margin')  # 低〜中難易度のみ設定される（None=常に最善手）
            if random_margin is not None and (not isinstance(random_margin, int) or random_margin < 0):
                raise ValueError(f"random_margin must be an integer >= 0, got {random_margin!r}")

            # 定石（Opening Book）を優先参照し、ヒットしなければ通常の探索にフォールバックする
            move = decide_move(ai, board, player, depth, time_ms, random_margin)

            if move is None:
                # 有効手なし → C# 側でパス処理が必要なことを通知する
                response = json.dumps({'error': 'no valid moves'})
            else:
                # 最善手の座標を JSON で返す
                result = {'row': move[0], 'col': move[1]}
                # 定石を使わない難易度では、偶然定石の形になっても名前を出さない
                if depth >= _MIN_OPENING_BOOK_DEPTH:
                    name = opening_book.name_for(board, player, move)
                    if name is not None:
                        result['opening'] = name
                response = json.dumps(result)

        except BaseException as e:  # 予期せぬ例外もプロセスを継続させ C# 側へ JSON でエラー通知するため意図的に broad except。
            # Rust バックエンド（othello_ai_rust）の panic は pyo3_runtime.PanicException
            # として送出され、これは Exception ではなく BaseException 直下のため except Exception
            # では捕捉できない（Issue #116）。個別の入力検証（Rust 側の validate_request）を
            # 素通りした未知の panic に対する多重防御として BaseException で受ける。
            response = json.dumps({'error': str(e)})

        # flush=True で即座に出力する（C# の ReadLine がブロッキング待機しているため必須）
        print(response, flush=True)


if __name__ == '__main__':
    main()
