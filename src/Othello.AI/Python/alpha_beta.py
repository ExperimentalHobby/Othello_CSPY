"""
alpha_beta.py - AI バックエンド選択シム

オセロ AI の実装を 2 系統から選択する薄いシム:
    1. Rust 拡張モジュール othello_ai_rust（PyO3 製）が import できればそれを使う（高速）
    2. import に失敗した場合は純 Python 実装（alpha_beta_py.AlphaBetaAI）にフォールバックする

どちらも AlphaBetaAI クラスの同一インターフェース
（get_best_move(board, player, depth) -> tuple[int, int] | None）を提供するため、
呼び出し側（ai.py）は実装の違いを意識する必要がない。

C# ↔ Python の JSON プロトコルや ai.py のメインループは一切変更されない。
"""

try:
    # PyO3 製の Rust 拡張。ビルド済み(.pyd/.so)が import パス上にあれば成功する。
    import othello_ai_rust as _rust
except ImportError:
    _rust = None

# どちらのバックエンドで動作しているかを示す（テストや診断用）。
BACKEND = "rust" if _rust is not None else "python"


if _rust is not None:
    class AlphaBetaAI:
        """
        Rust 拡張 othello_ai_rust に処理を委譲する AI。
        着手選択の挙動は純 Python 版（alpha_beta_py.AlphaBetaAI）と厳密に一致する。
        ステートレスなので 1 インスタンスで全リクエストを処理できる。
        """

        def get_best_move(self, board, player, depth):
            """
            指定した盤面・プレイヤー・探索深さで最善手を返す。

            Args:
                board (list[list[int]]): 現在の盤面（8×8、0=Empty, 1=Black, 2=White）
                player (int): AI が担当するプレイヤーの色（1=Black, 2=White）
                depth (int): アルファベータ探索の最大深さ

            Returns:
                tuple[int, int] | None: 最善手の (row, col)、有効手なしの場合は None
            """
            return _rust.get_best_move(board, player, depth)

        def get_candidate_moves(self, board, player, depth, margin):
            """
            評価値が「最善 − margin」以上の手を返す。Rust 実装に委譲する。

            Args:
                board (list[list[int]]): 現在の盤面（8×8、0=Empty, 1=Black, 2=White）
                player (int): AI が担当するプレイヤーの色（1=Black, 2=White）
                depth (int): アルファベータ探索の最大深さ
                margin (int): 最善手との評価値の差をどこまで許すか

            Returns:
                list[tuple[int, int]]: 候補手。有効手がない場合は空リスト
            """
            # ビルドし直す前の古い拡張には関数がない。候補を使うのは浅い探索だけなので純 Python で代替する
            if not hasattr(_rust, "get_candidate_moves"):
                import alpha_beta_py
                return alpha_beta_py.AlphaBetaAI().get_candidate_moves(board, player, depth, margin)
            return _rust.get_candidate_moves(board, player, depth, margin)

        def get_best_move_timed(self, board, player, max_depth, time_ms):
            """
            反復深化探索（Iterative Deepening）で最善手を返す。
            Rust 実装に委譲する。

            Args:
                board (list[list[int]]): 現在の盤面（8×8、0=Empty, 1=Black, 2=White）
                player (int): AI が担当するプレイヤーの色（1=Black, 2=White）
                max_depth (int): 反復深化の最大深さ
                time_ms (int): 時間制限（ミリ秒）

            Returns:
                tuple[int, int] | None: 最善手の (row, col)、有効手なしの場合は None
            """
            return _rust.get_best_move_timed(board, player, max_depth, time_ms)
else:
    # Rust 拡張が無い環境向けの純 Python フォールバック
    # `as AlphaBetaAI`（冗長な自己再代入）は意図的な再エクスポートであることを示す標準的な記法。
    # Ruff/Pyflakes はこの記法を認識し F401（未使用インポート）を出さない。
    from alpha_beta_py import AlphaBetaAI as AlphaBetaAI
