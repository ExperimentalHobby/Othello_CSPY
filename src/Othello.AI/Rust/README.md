# Othello.AI/Rust — PyO3 Rust 拡張

オセロ AI の探索本体を Rust で実装した PyO3 拡張クレート。  
Python 層（`src/Othello.AI/Python/`）が `othello_ai_rust.get_best_move()` / `othello_ai_rust.get_best_move_timed()` を呼び出すことで、アルファベータ探索を高速に実行します。Rust 拡張が未ビルドの環境では純 Python 実装に自動フォールバックします。

> **AI 層全体の概要・フォールバック構成は [../README.md](../README.md) を参照してください。**  
> アルゴリズム・評価関数・IPC プロトコルの詳細は [../Python/README.md](../Python/README.md) を参照してください。  
> C# フォールバック AI については [../CSharp/README.md](../CSharp/README.md) を参照してください。

---

## 前提ツール

| ツール | 用途 |
|--------|------|
| [Rust toolchain](https://rustup.rs/) | `cargo build` / `cargo test` |
| [maturin](https://github.com/PyO3/maturin) | PyO3 拡張のビルド（`py -m pip install --user maturin`） |
| MSVC `link.exe`（Windows） | C リンカ（VS Build Tools に同梱） |
| Python 3.8 以上 | maturin のビルド時に 1 つ必要 |

---

## ビルド手順

```powershell
# リポジトリルートから実行
pwsh -File src/Othello.AI/Rust/build_rust.ps1
```

スクリプトが行うこと:

1. `maturin build --release` で abi3 ホイール（`.whl`）を生成
2. ホイール内の拡張モジュール（`othello_ai_rust.pyd` / `othello_ai_rust*.so`）を `src/Othello.AI/Python/` へ配置
3. 以降の `dotnet build` が `.pyd`/`.so` を出力ディレクトリへコピーし、実行時に Python が Rust 実装を import する

> **Windows の `.pyd` ロック対策**: Python プロセスが `.pyd` を読み込み中にビルドすると `IOException` が発生することがあります。スクリプトは最大 5 回（1 秒間隔）リトライするため、通常はそのまま再実行するか、Python プロセスを終了してから再試行してください。

---

## テスト

Rust ロジックの単体テストは `src/lib.rs` の `#[cfg(test)]` モジュールに記述されています。
PyO3 を切り離したピュア Rust として実行するため `--no-default-features` を指定します。

```bash
cargo test --manifest-path src/Othello.AI/Rust/Cargo.toml --no-default-features
```

Python と Rust の着手一致確認（固定深さ・反復深化の両経路）は `src/Othello.AI/Python/test_parity.py` で行います（Rust 未ビルド時は自動スキップ）。

```bash
py -m unittest discover -s src/Othello.AI/Python -p "test_*.py"
```

---

## 探索シーケンス

![Rust アルファベータ探索シーケンス](https://www.plantuml.com/plantuml/svg/TLHDJnfH5DtFhtXr1H5QtP9gr4HsjgOB4nCICi2eamup10OhNJ4pbOAA5HCbjbgLqjPeIqLjrHJhmZq_mkk0hlmBlVE0OGRnhURDE_UyS-x76uh9R5IEXmL6vcM18w_YCPc0MW3j0BGrK7T1sm2j0kfbRRbGFoc0UagtPT2EGJrdc0Y6yq4-meeowHbFo3EIw1CTh12POVq1JcQVHXBE7iB6oFYa7HlWOh8_BCroZiRvo9Zzl4tXSFf4IAxegQn-TWZ978KFZzZXt2mhn5cvnJOwqVtOFyMBhD02UHbcV9Au1_5ouY7JdEnlgmf8R3Ja8X61JN1H5mbn4Nd6oR11cPz57aCkWr7MMBo23z7Wc3tQqA_j67dJra7Tfnz9qFPf3W_lA-cRYspzedJtFWlAvTr6zcud1Ue5XQNlAnc64IGfGlILTxNDZBvmNiii4WTA2ZePWikY8io-vcpg3PIfme8U7a6q9SCYDuVU6p7KgRlVvHEhPHUf7ha87_E7sJa-pB_bnUc1ALQ8SNPICojO5Vg32cvsZBPCdMJG9wKcWwIFWB88Ij7q0ueAweBXbJGNAcpfxCojarodLYrUdORIPzKZKljqKbi_1ErlxVEMdauZevukwgMFFX7lhfQlCryH1CftKB6vjMPoZSiuCTJGpGfompyP621z67MRorWCTCeRdK1vPkVPQsv2pUHWJxR-OQ2xPSzQV1mfKB4f2lffoIVsaZ4fm0kydC0jkSgJ_ZwJ8SHryd9O5d9pjdkRd0Tb3rJLajrzKFBeflvRrSl9BZwy5X_D4UdU_mzDUTkcl6rJ-k8MABiUL8ohjxvzZ0wkyhZhfKG-yVPe1vISXxWV8DnDX5vP0oMhfrCKrzsvj-sy_k6Vlha7MXwq7w0MGIiQLLDAcDM7YG0jXwb-fDyiS_7eI3onpOIzw6Ot6PojqJGhotHuQ8sCPOpf8nGBIb6ksTAqWVMLfJgIAB_q-JGe1xVVZ0cYS_G5b6t3dRfQ__EpjgGOlgW8WnD9yOtpa9SHcPV4vuwez0OV1Kbm3bBMZjmWFNaXYPn1OH69hzqGCiR3mdy0)

<details>
<summary>PlantUML ソース</summary>

```plantuml
@startuml
title Rust アルファベータ探索シーケンス

participant "Python\n(alpha_beta.py)" as PY
participant "best_move()" as BM
participant "alpha_beta()\n【再帰】" as AB
participant "evaluate()" as EV
participant "evaluate_final()" as EF

PY -> BM : get_best_move(board, player, depth)
activate BM

BM -> BM : get_valid_moves(board, player)\nムーブオーダリング（位置重み降順ソート）

loop 各有効手 (r, c)
    BM -> BM : make_move(board, r, c, player)
    BM -> AB : alpha_beta(next_board, depth-1,\nα, β, is_maximizing=false, player)
    activate AB

    loop 探索ノード（depth > 0 かつ有効手あり）
        AB -> AB : get_valid_moves() → make_move()\nα/β 更新・枝刈り判定\n（α≥β でカット）
    end

    alt depth == 0（葉ノード）
        AB -> EV : evaluate(board, player)
        activate EV
        EV --> AB : 位置重みスコア差\n+ Mobility差 × 10
        deactivate EV
    else 両者とも有効手なし（終局）
        AB -> EF : evaluate_final(board, player, depth)
        activate EF
        EF --> AB : 勝ち: 10000+石差×100+depth\n負け: -10000+石差×100-depth\n引き分け: 0
        deactivate EF
    else 現在プレイヤーのみ有効手なし（パス）
        AB -> AB : alpha_beta(board, depth-1,\nα, β, !is_maximizing, player)
    end

    AB --> BM : スコア
    deactivate AB

    BM -> BM : best_score 更新\n（同点は先に見つかった手を維持）
end

BM --> PY : Option<(row, col)>\n（有効手なしは None）
deactivate BM
@enduml
```

</details>

---

## ファイル構成

| ファイル | 内容 |
|---------|------|
| `src/lib.rs` | 探索・評価・盤面操作の全実装 + 単体テスト |
| `Cargo.toml` | クレート定義。`python` フィーチャで PyO3 バインディングを有効化 |
| `pyproject.toml` | maturin ビルド設定（abi3-py38） |
| `build_rust.ps1` | ビルド & 拡張モジュール配置ヘルパー（PowerShell）。`.pyd` ロック時は最大 5 回リトライ |
